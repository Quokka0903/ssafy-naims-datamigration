using System.Data;
using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services.Spectrogram;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 스니펫 테이블(STD_NB/AI/TR_SNIPPET)의 blob·산출 컬럼을 파일에서 채운다.
///
///   · GRAM blob   : 레거시 .grm 을 R8 66B 로 변환 (GramConverter)
///   · AUDIO blob  : .wav 원본 바이트
///   · 파일명       : 소스 GRAM_FILENAME / AUDIO_FILENAME
///   · BIN_NUM / FRAME_NUM / FREQ / GRAM_TYPE : 그램 헤더에서 산출
///   · SNIPPET_*_DATETIME / SAMPLING_RATE     : wav 헤더에서 산출
///   · TR SPECTROGRAM_* : 그램이 없으므로 빈 byte / -1 / 계산값
///
/// 한 소스 행에 여러 blob·산출 컬럼이 있으므로, "파일에서만 파생되는 값"은 파일명 조합
/// 단위로 한 번만 로드해 캐시한다. DET_DATE/NO_FRAME 등 행마다 달라지는 입력에서
/// 파생되는 컬럼(SNIPPET_*_DATETIME, SPECTROGRAM_FRAME_PER_SEC)은 캐시하지 않고
/// 행마다 다시 계산한다 — 같은 파일을 참조하는 다른 행이 이전 행의 시각·프레임 값을
/// 재사용하지 않게 하기 위함이다.
/// 필수 파일이 없으면 예외를 던져 해당 행을 건너뛰게 한다(실행기가 catch).
/// </summary>
public sealed partial class SnippetContentProvider
{
    private readonly SnippetFileResolver _resolver;
    private readonly Action<string> _log;

    // [찾기:스펙트로그램] TR 스니펫은 소스에 .grm 이 없어 원음 WAV 에서 스펙트로그램을 생성한다.
    //   구현은 인터페이스 뒤에 두어, 실제 산출물(.dll)이 확정되면 이 한 줄만 바꾸면 된다.
    private readonly ISpectrogramGenerator _spectro = new ManagedStftSpectrogramGenerator();
    private bool _spectroNoticeLogged;

    /// <summary>현재 캐시 조합의 원음 WAV 실제 경로(스펙트로그램 생성 입력).</summary>
    private string _audioPath = "";

    /// <summary>현재 캐시 조합의 원음 wav 원본 바이트(파일 파생). bext 보정은 행마다 이 위에서 한다.</summary>
    private byte[] _audioRaw = Array.Empty<byte>();
    private string _audioName = "";

    // 이 컬럼들은 이 제공자가 값을 만든다 (테이블별).
    private static readonly HashSet<string> Handled = new(StringComparer.OrdinalIgnoreCase)
    {
        // NB
        "CLASSIFI_NB_GRAM_SNIPPET_FILE", "CLASSIFI_NB_AUDIO_SNIPPET_FILE",
        "STD_NB_GRAM_SNIPPET_FILE_NAME", "STD_NB_AUDIO_SNIPPET_FILE_NAME",
        // AI
        "GRAM_FILE", "AUDIO_FILE", "GRAM_FILE_NAME", "AUDIO_FILE_NAME",
        // TR
        "SPECTROGRAM_DATA", "SPECTROGRAM_START_FREQ", "SPECTROGRAM_END_FREQ", "SPECTROGRAM_FRAME_PER_SEC",
        // 공통 산출
        "BIN_NUM", "FRAME_NUM", "FREQ_MIN", "FREQ_MAX", "RESOLUTION", "GRAM_TYPE",
        "SNIPPET_START_DATETIME", "SNIPPET_END_DATETIME", "SAMPLING_RATE",
        // [찾기:음원구간] 음원 구간의 절대 시각. 2026-11-05 에 옛 열(A_START/END_MILLISEC·MICROSEC)이
        //   삭제되고 이 datetime2(7) 열로 갈렸다. NB 는 접미 없음, AI·TR 은 _KST 다(이름 비대칭).
        "A_START_DATETIME", "A_END_DATETIME", "A_START_DATETIME_KST", "A_END_DATETIME_KST",
        // 영상자료(STD_REFERENCE_DATA): IMG_FILENAME 이 가리키는 실제 이미지 바이트
        "FILE_DATA",
        // [NAIMS-ISSUE:FLAG-FILE] 국가 국기(STD_COUNTRY_CODES): FLAG_FILENAME 이 가리키는 이미지 바이트.
        //   소스는 파일명(FLAG_FILENAME), 타겟은 blob(FLAG_FILE) 이라 이름이 안 맞아 자동 대응이 안 됐고,
        //   컬럼이 nullable 이라 조용히 NULL 로 들어가고 있었다 — 어떤 게이트에도 걸리지 않았다.
        "FLAG_FILE",
    };

    // [NAIMS-ISSUE:EMPTY-ON-MISSING] 파일이 없어도 행은 넣는다(사용자 결정, 2026-08-19).
    //   blob 은 빈 byte[] 로 두고, 그 파일에서 파생되던 NOT NULL 컬럼은 0/기본값으로 채운다.
    //   ⚠ 0 은 "값이 0" 이 아니라 "자료 없음" 이다. 그럴듯한 값을 지어내지 않는 이유가 그것이다 —
    //   나중에 파일을 확보해 재구축할 때 무엇이 비어 있었는지 눈으로 가려낼 수 있어야 한다.
    private readonly bool _emptyOnMissing;
    private readonly Action<string, string>? _onMissing;

    // [찾기:파일부재해결]
    /// <summary>사람이 리허설에서 정한 파일별 결정(파일명 → 결정). 없으면 종전 동작.</summary>
    private readonly IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision> _manual;

    /// <summary>사용자가 '이 파일이 없으면 행을 버린다' 고 정한 경우.</summary>
    public sealed class ManualFileDiscardException : Exception
    {
        public ManualFileDiscardException(string message) : base(message) { }
    }

    /// <param name="emptyOnMissing">true 면 파일이 없어도 빈 blob 으로 행을 적재한다(false 면 그 행을 스킵).</param>
    /// <param name="onMissing">(종류, 파일명) 통지 — 호출부가 건수를 집계한다.</param>
    /// <param name="manual">파일별 사람의 결정(버림/대체). 없으면 전부 기본(빈 값 적재).</param>
    public SnippetContentProvider(IReadOnlyList<string> roots, Action<string> log,
        bool emptyOnMissing = false, Action<string, string>? onMissing = null,
        IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision>? manual = null)
    {
        _log = log ?? (_ => { });
        Bext = new AudioBextStage(_log);
        _emptyOnMissing = emptyOnMissing;
        _onMissing = onMissing;
        _manual = manual ?? new Dictionary<string, DbToDbOptions.MissingFileDecision>(StringComparer.OrdinalIgnoreCase);
        var specs = roots.Select((r, i) => new SnippetFileResolver.RootSpec($"우선{i + 1}", r));
        _resolver = new SnippetFileResolver(specs, _log);
    }

    /// <summary>파일 부재를 빈 값으로 대체했음을 기록한다(종류별 1회 로그 + 호출부 집계).</summary>
    // [NAIMS-ISSUE:EMPTY-ON-MISSING] 부재 통지는 '파일 조합' 단위로만 한 번 일어난다(캐시 때문).
    //   그래서 통지만으로는 "몇 행이 영향받았는지" 를 셀 수 없다 — 같은 파일을 여러 행이 참조하면
    //   두 번째 행부터는 캐시에 걸려 통지가 없다. 행 단위 목록은 호출부가 이 속성을 매 행 읽어서 만든다.
    /// <summary>지금 캐시된 파일 조합에서 없던 파일들(종류, 파일명). 행마다 유효하다.</summary>
    public IReadOnlyList<(string Kind, string File)> CurrentMissing => _missingForKey;
    private List<(string Kind, string File)> _missingForKey = new();

    private void NoteMissing(string kind, string fileName)
    {
        _missingForKey.Add((kind, fileName));
        _onMissing?.Invoke(kind, fileName);
        if (_missingLogged.Add(kind))
            _log($"  · {kind} 파일 부재 → 빈 값으로 적재합니다 (예: {fileName}). " +
                 "파일 확보 후 전량 재구축하면 채워집니다.");
    }
    private readonly HashSet<string> _missingLogged = new(StringComparer.Ordinal);

    // [찾기:파일부재해결]
    /// <summary>
    /// 리졸버가 못 찾은 파일에 대해 사람의 결정을 적용한다.
    /// </summary>
    /// <returns>대체할 파일의 전체 경로. null 이면 결정이 없다는 뜻이라 호출부가 종전대로 처리한다.</returns>
    /// <exception cref="ManualFileDiscardException">사용자가 '행 버림' 으로 정한 경우.</exception>
    private string? ManualPath(string kind, string fileName)
    {
        if (!_manual.TryGetValue(fileName, out var d)) return null;

        if (d.Action == DbToDbOptions.MissingFileDecision.Discard)
            throw new ManualFileDiscardException($"{kind} 파일 없음({fileName}) — 사용자가 '행 버림' 으로 지정한 행");

        if (d.Action == DbToDbOptions.MissingFileDecision.Substitute
            && !string.IsNullOrWhiteSpace(d.SubstitutePath))
        {
            if (File.Exists(d.SubstitutePath)) return d.SubstitutePath;
            // 지정한 대체 파일마저 없으면 조용히 빈 값으로 내려가지 않고 사실을 남긴다.
            _log($"  · {kind} 대체 파일이 지정된 경로에 없습니다: {d.SubstitutePath}");
        }
        return null;
    }

    private const long MsPerDayL = 24L * 60 * 60 * 1000;

    /// <summary>레거시가 "값 없음" 으로 쓰는 날짜. 1970-01-01 계열은 전부 자리표시자다.</summary>
    private static readonly DateTime NoDate = new(1970, 1, 1);

    public bool Handles(string targetTable, string column) =>
        (IsSnippetTable(targetTable) && Handled.Contains(column))
        || (IsRefDataTable(targetTable) && column.Equals("FILE_DATA", StringComparison.OrdinalIgnoreCase))
        || (IsCountryTable(targetTable) && column.Equals("FLAG_FILE", StringComparison.OrdinalIgnoreCase));

    private static bool IsSnippetTable(string t) => t.ToUpperInvariant() is
        "STD_NB_SNIPPET" or "STD_AI_SNIPPET" or "STD_TR_SNIPPET";

    private static bool IsRefDataTable(string t) =>
        t.Equals("STD_REFERENCE_DATA", StringComparison.OrdinalIgnoreCase);

    /// <summary>국가표 — 국기 이미지(CTRYIMAGE)를 blob 으로 싣는다.</summary>
    private static bool IsCountryTable(string t) =>
        t.Equals("STD_COUNTRY_CODES", StringComparison.OrdinalIgnoreCase);

    /// <summary>능동식별 스니펫 — 그램 blob 규약이 NB 와 달라(R8 66B) 별도 분기가 필요하다.</summary>
    private static bool IsAiSnippetTable(string t) =>
        t.Equals("STD_AI_SNIPPET", StringComparison.OrdinalIgnoreCase);

    // ── 파일 단위 캐시 ──
    // ⚠ 단일 스레드 전제: 실행기(DbToDbExecutor)가 행을 순차 처리하므로 잠금 없이
    //   마지막 파일 조합 하나만 캐시한다. 병렬 처리로 바꾸면 이 캐시(그리고 리졸버의
    //   인덱스 캐시)부터 재설계해야 한다.
    // 캐시 키는 "타겟 테이블 + 파일명 조합"이며, 캐시 값도 파일에서만 파생된 것만 담는다.
    // (과거: DET_DATE/NO_FRAME 파생 값까지 이 키로 캐시해, 같은 파일을 참조하는
    //  다른 행이 이전 행의 SNIPPET_*_DATETIME·FRAME_PER_SEC 를 재사용하는 버그가 있었다.)
    private string _fileKey = "";
    private Dictionary<string, object?> _fileCache = new(StringComparer.OrdinalIgnoreCase);
    private WavHeaderInfo _wav;                 // 행 파생 계산에 쓰는 wav 헤더 (파일 파생)
    private bool _rawFloatNoticeLogged;         // RawFloat 안내 로그는 1회만 (로그 홍수 방지)
    private bool _aiTagRewriteLogged;           // AI 태그 교정 안내도 1회만

    // [NAIMS-ISSUE:TR-SPECTRO-NONDETERMINISTIC] TR 스펙트로그램 산출물(파일 파생)만 캐시하고,
    //   blob 직렬화는 행마다 한다 — blob 안에 들어가는 시각이 행의 DET_DATE 에서 나오기 때문.
    //   예전에는 DateTime.UtcNow 로 직렬화해서 (ㄱ) 같은 wav 를 쓰는 다른 행이 첫 행의 시각을
    //   물려받고 (ㄴ) 실행할 때마다 바이트가 달라져 재실행 대조 자체가 불가능했다.
    private SpectrogramResult? _trSpectro;

    // [NAIMS-ISSUE:SNIPPET-ABS-TIME] 그램 헤더의 자정 이후 밀리초(있으면).
    //   NB 는 DB 의 A_START_TIME 이 <전부 0> 이다(실측 30/30) — 시각을 .grm 헤더에 갖고
    //   DB 에는 안 넣는 체계다. DB 만 보면 스니펫 시각이 자정이 되어, 같은 행인데
    //   그램 축은 10:14 인데 SNIPPET_START_DATETIME 은 00:00 인 모순이 생긴다.
    private long _gramStartMs = -1, _gramEndMs = -1;

    // [NAIMS-ISSUE:SNIPPET-ABS-TIME] 그램 blob 은 <행 파생> 이다 — 파일 캐시에 담지 않는다.
    //   blob 안의 시각이 행의 A_START_TIME 에서 나올 수 있기 때문이다. 캐시에 담으면 같은 .grm 을
    //   참조하는 두 번째 행이 첫 행의 시각을 물려받는다(TR 스펙트로그램에서 이미 겪은 버그).
    //   그래서 <파싱 결과>만 캐시하고(파일 파생), 바이트 직렬화는 행마다 한다.
    // [찾기:NDID] 원음 자체가 적어 둔 구간 시각(파일 파생).
    private NdidChunk.Times? _ndid;

    private LegacyGrm? _gramLegacy;          // 파싱 결과(파일 파생)
    private byte[] _gramPassthrough = Array.Empty<byte>();   // 이미 R8 인 파일은 그대로 통과

    // [NAIMS-ISSUE:EMPTY-ON-MISSING] AI 그램이 빈 상태에서 STD_AI_SPECTROGRAM 자식행을 만들면
    //   전시 측이 예외를 던진다. AIATUSW StdDBAISnippetItemViewModel.Init 은
    //   (U8GramFile != null && ISpectrogram != null) 일 때만 그리는데, 빈 배열은 null 이 아니라
    //   이 관문을 통과하고 ArGramCodec 역직렬화에서 "AR Gram 역직렬화 실패" 로 터진다.
    //   자식행을 만들지 않으면 ISpectrogram 이 null 이라 관문에서 걸려 빈 화면으로 지나간다.
    //   자료가 없을 때 목표는 "예쁘게 보이기" 가 아니라 "터지지 않기" 다.
    private bool _aiGramEmpty;

    public bool Resolve(TablePlan plan, TargetColumn tc,
        IReadOnlyDictionary<string, object?> row, out object? value)
    {
        EnsureFiles(plan, row);

        // [찾기:음원구간] 음원 구간 시각도 행 파생이다(이 행의 NDID·DET_DATE·wav 길이에서 나온다).
        if (SnippetAudioRegion.IsColumn(tc.Name))
            return TryAudioRegionTime(tc.Name, row, out value);

        // [찾기:bext보정] 원음 blob 의 bext 시각도 행의 DET_DATE 에서 나온다 → 행 파생.
        if (AudioBextStage.IsAudioColumn(tc.Name)) { value = AudioBlobForRow(row); return true; }

        // 행 파생 컬럼: 캐시하지 않고 이 행의 DET_DATE/NO_FRAME 으로 매번 계산
        switch (tc.Name.ToUpperInvariant())
        {
            case "SNIPPET_START_DATETIME":
            case "SNIPPET_END_DATETIME":
            case "SPECTROGRAM_FRAME_PER_SEC":
            case "SPECTROGRAM_DATA":
            // [NAIMS-ISSUE:SNIPPET-ABS-TIME] 그램 blob 안의 시각이 행에서 나올 수 있다 → 행 파생.
            case "CLASSIFI_NB_GRAM_SNIPPET_FILE":
            case "GRAM_FILE":
                return TryRowDerived(plan.TargetTable, tc.Name, row, out value);
        }

        return _fileCache.TryGetValue(tc.Name, out value);
    }

    /// <summary>선두 2바이트가 AR 그램 태그 "A0" 인지.</summary>
    private static bool IsA0(byte[] b) => b.Length >= 2 && b[0] == (byte)'A' && b[1] == (byte)'0';

    /// <summary>같은 안내를 이관 1회당 한 번만 남긴다(로그 홍수 방지).</summary>
    private void WarnOnce(ref bool flag, string message)
    {
        if (flag) return;
        flag = true;
        _log(message);
    }

    /// <summary>파일 인덱스가 부분 실패였으면 "없음" 판정이 불확실함을 예외 문구에 덧붙인다.</summary>
    private static string PartialNote(SnippetFileResolver.Resolved r)
        => r.IndexIncomplete ? " (⚠ 파일 인덱스 부분 실패 — 실제로는 존재할 수 있음)" : "";

    private static void Put(Dictionary<string, object?> c, string key, object? v)
    {
        if (!Handled.Contains(key)) return;   // 안전
        c[key] = v ?? (object)DBNull.Value;
    }

    // [NAIMS-ISSUE:FILENAME-PAD] CHAR(80) 공백패딩 미Trim 시 전체 스킵
    // 파일명 컬럼이 레거시 CHAR(80) 공백 패딩인 경우가 있어(Oracle 소스 실측) 반드시 Trim 한다.
    // 패딩된 이름으로는 리졸버가 파일을 못 찾아 스니펫이 전부 스킵된다.
    private static string Str(object? v) => (v == null || v is DBNull) ? "" : (Convert.ToString(v) ?? "").Trim();
    private static long ToLong(object? v)
    {
        if (v == null || v is DBNull) return 0;
        return long.TryParse(Convert.ToString(v), out var l) ? l : 0;
    }

    private static int ToInt(object? v)
    {
        if (v == null || v is DBNull) return 0;
        return int.TryParse(Convert.ToString(v), out var i) ? i : 0;
    }
}
