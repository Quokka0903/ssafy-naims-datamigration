using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 파일에서만 파생되는 값(원음 · 그램 · 국기 · 영상 · TR 스펙트로그램)의 캐시 구축.
public sealed partial class SnippetContentProvider
{

    /// <summary>이 행이 참조하는 파일 조합의 "파일 파생" 캐시를 준비한다.</summary>
    private void EnsureFiles(TablePlan plan, IReadOnlyDictionary<string, object?> row)
    {
        string audioName = Str(row.GetValueOrDefault("AUDIO_FILENAME"));
        string gramName = Str(row.GetValueOrDefault("GRAM_FILENAME"));
        string imgName = Str(row.GetValueOrDefault("IMG_FILENAME"));
        string flagName = Str(row.GetValueOrDefault("FLAG_FILENAME"));
        string key = plan.TargetTable + "|" + audioName + "|" + gramName + "|" + imgName + "|" + flagName;
        if (key == _fileKey) return;

        // 구축 실패(파일 없음 등 예외) 시 이전 조합의 캐시가 이 키로 재사용되지 않도록
        // 먼저 비우고, 성공했을 때만 키를 확정한다.
        _fileKey = "";
        _wav = default;
        _trSpectro = null;
        _gramStartMs = -1; _gramEndMs = -1;
        _gramLegacy = null; _gramPassthrough = Array.Empty<byte>();
        _ndid = null;
        _audioRaw = Array.Empty<byte>();
        _aiGramEmpty = false;
        _missingForKey = new List<(string, string)>();
        _fileCache = BuildFileCache(plan.TargetTable, audioName, gramName, imgName, flagName);
        _fileKey = key;
    }

    /// <summary>
    /// 파일에서만 파생되는 값을 로드·산출한다. 행 파생 값(시각·프레임률)은 여기서 만들지 않는다.
    /// </summary>
    private Dictionary<string, object?> BuildFileCache(
        string target, string audioName, string gramName, string imgName, string flagName)
    {
        var c = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        // ── 국가 국기(STD_COUNTRY_CODES): FLAG_FILENAME → CTRYIMAGE 의 이미지 원본 ──
        if (IsCountryTable(target)) return PutCountryFlag(c, flagName);

        // ── 영상자료(STD_REFERENCE_DATA): IMG_FILENAME 이 가리키는 이미지 원본을 FILE_DATA 로 ──
        if (IsRefDataTable(target)) return PutReferenceImage(c, imgName);

        bool isTr = target.Equals("STD_TR_SNIPPET", StringComparison.OrdinalIgnoreCase);
        bool isAi = IsAiSnippetTable(target);

        _ = LoadAudio(audioName);   // 결과는 _audioRaw / _wav / _ndid / _audioPath 에 남는다

        // ── GRAM (.grm → R8) : TR 은 그램 없음 ──
        var (legacy, gram, r8Bytes) = !isTr && !string.IsNullOrWhiteSpace(gramName)
            ? LoadGram(gramName, isAi)
            : (null, null, Array.Empty<byte>());

        // ── 컬럼별 값 ──
        // 파일명
        Put(c, "STD_NB_AUDIO_SNIPPET_FILE_NAME", audioName);
        Put(c, "AUDIO_FILE_NAME", audioName);
        Put(c, "STD_NB_GRAM_SNIPPET_FILE_NAME", gramName);
        Put(c, "GRAM_FILE_NAME", gramName);

        // blob — 원음(CLASSIFI_NB_AUDIO_SNIPPET_FILE / AUDIO_FILE)은 여기서 넣지 않는다.
        // bext 에 들어갈 시각이 행의 DET_DATE 에서 나오므로 <행 파생>(TryRowDerived → AudioBlobForRow)이다.
        // 원본 바이트는 LoadAudio 가 _audioRaw 에 두었다(audioBytes).

        // 그램 blob(CLASSIFI_NB_GRAM_SNIPPET_FILE / GRAM_FILE)은 여기서 넣지 않는다 —
        // 행마다 시각이 달라질 수 있어 <행 파생>(TryRowDerived → BuildGramBlob)으로 옮겼다.
        // 여기 남겨 두면 파일 캐시 값이 먼저 잡혀 같은 .grm 을 쓰는 행끼리 시각이 물려진다.
        PutGramFile(c, isAi, r8Bytes, legacy, gramName);
        PutGramHeader(c, legacy, gram, gramName);

        // wav 헤더 산출값 — 파일 파생인 샘플레이트만 여기서.
        // (SNIPPET_*_DATETIME 은 DET_DATE 파생이라 TryRowDerived 에서 행마다 계산)
        if (_wav.IsValid) Put(c, "SAMPLING_RATE", _wav.SampleRate);
        else if (_emptyOnMissing) Put(c, "SAMPLING_RATE", 0);   // 0 = 자료 없음

        if (isTr) PutTrSpectrogram(c, audioName);
        return c;
    }

    /// <summary>
    /// 국기 원본을 FLAG_FILE 로 싣는다.
    /// [NAIMS-ISSUE:FLAG-FILE] 파일명이 비어 있는 국가는 국기가 없는 것이 정상이므로
    ///   '파일 부재' 로 세지 않는다 — 참조 자체가 없는 것과 참조가 깨진 것은 다르다.
    /// </summary>
    private Dictionary<string, object?> PutCountryFlag(Dictionary<string, object?> c, string flagName)
    {
        if (flagName.Length == 0) { Put(c, "FLAG_FILE", DBNull.Value); return c; }
        var flag = _resolver.Resolve(flagName);
        string? flagPath = flag.Found ? flag.FullPath : ManualPath("국기", flagName);
        if (flagPath == null)
        {
            if (!_emptyOnMissing)
                throw new IOException($"국기 파일 없음: {flagName}" + PartialNote(flag));
            NoteMissing("국기", flagName);
            Put(c, "FLAG_FILE", Array.Empty<byte>());
            return c;
        }
        Put(c, "FLAG_FILE", File.ReadAllBytes(flagPath));
        return c;
    }

    /// <summary>영상자료 이미지 원본을 FILE_DATA 로 싣는다. 파일명이 비면 결함이다.</summary>
    private Dictionary<string, object?> PutReferenceImage(Dictionary<string, object?> c, string imgName)
    {
        if (string.IsNullOrWhiteSpace(imgName))
            throw new IOException("IMG_FILENAME 이 비어 있음");
        var img = _resolver.Resolve(imgName);
        string? imgPath = img.Found ? img.FullPath : ManualPath("영상", imgName);
        if (imgPath == null)
        {
            if (!_emptyOnMissing)
                throw new IOException($"이미지 파일 없음: {imgName}" + PartialNote(img));
            NoteMissing("영상", imgName);
            Put(c, "FILE_DATA", Array.Empty<byte>());
            return c;
        }
        Put(c, "FILE_DATA", File.ReadAllBytes(imgPath));
        return c;
    }

    /// <summary>원음(wav)을 읽는다. 헤더 · 경로 · NDID 구간 시각을 캐시에 남긴다. 없으면 빈 배열.</summary>
    private byte[] LoadAudio(string audioName)
    {
        _audioPath = "";
        _audioRaw = Array.Empty<byte>();
        _audioName = audioName;
        if (string.IsNullOrWhiteSpace(audioName)) return Array.Empty<byte>();

        var a = _resolver.Resolve(audioName);
        string? aPath = a.Found ? a.FullPath : ManualPath("원음(wav)", audioName);
        if (aPath == null)
        {
            if (!_emptyOnMissing)
                throw new IOException($"wav 파일 없음: {audioName}" + PartialNote(a));
            NoteMissing("원음(wav)", audioName);
            // audioBytes 는 빈 채로 둔다. _wav 무효 · _audioPath 빈 문자열 →
            // 아래에서 파생 컬럼을 0 으로 채우고 스펙트로그램 생성도 건너뛴다.
            return Array.Empty<byte>();
        }

        var audioBytes = File.ReadAllBytes(aPath);
        _wav = WavHeader.TryRead(aPath);
        _audioPath = aPath;
        _ndid = NdidChunk.TryRead(audioBytes);   // [찾기:NDID] 원음이 적어 둔 구간 시각
        _audioRaw = audioBytes;
        return audioBytes;
    }

    /// <summary>
    /// .grm 을 읽어 R8 바이너리를 만든다(이미 R8 이면 그대로 통과, AI 는 "A0" 태그).
    /// 파일이 없고 빈 값 적재가 켜져 있으면 판독 결과 없이 돌려준다(아래 기본값 경로를 탄다).
    /// </summary>
    private (LegacyGrm? Legacy, GramConverter.ConvertResult? Gram, byte[] R8) LoadGram(string gramName, bool isAi)
    {
        var g = _resolver.Resolve(gramName);
        string? gPath = g.Found ? g.FullPath : ManualPath("그램(grm)", gramName);
        if (gPath == null && _emptyOnMissing)
        {
            NoteMissing("그램(grm)", gramName);
            return (null, null, Array.Empty<byte>());
        }
        if (gPath == null) throw new IOException($"grm 파일 없음: {gramName}" + PartialNote(g));

        var legacy = LegacyGrmReader.Read(gPath);
        if (legacy is { Ok: true } && legacy.EndTimeMs > legacy.StartTimeMs)
        {
            _gramStartMs = legacy.StartTimeMs;
            _gramEndMs = legacy.EndTimeMs;
        }

        // [NAIMS-ISSUE:AI-GRAM-R8] 이미 R8(66B) 인 파일은 변환 대상이 아니라 "그대로 통과" 다.
        //   예전에는 ToR8 이 Ok=false("이미 R8 포맷")를 돌려주는 것을 변환 실패로 보고
        //   행 전체를 스킵해, 최신 양식 그램일수록 이관되지 않는 역전이 있었다.
        _gramLegacy = legacy;
        if (legacy.Kind == LegacyGrmKind.R8)
            return (legacy, null, PassThroughR8(gPath, gramName, isAi));

        // 기준일(baseDate)은 태그·성공 여부에 영향이 없으므로 행의 DET_DATE 를 넘기지 않는다
        // — 이 캐시를 순수 파일 파생으로 유지하기 위함.
        // AI 는 원본 종류와 무관하게 "A0" 강제 — 타겟 컬럼 규약이 원본보다 우선한다.
        var gram = GramConverter.ToR8(legacy, null, forceTag: isAi ? "A0" : null);
        if (gram is { Ok: false })
            throw new InvalidDataException($"grm 변환 실패({gramName}): {gram.Message}");
        return (legacy, gram, gram != null ? gram.Data : Array.Empty<byte>());
    }

    /// <summary>
    /// 이미 R8 인 그램 파일을 그대로 쓴다.
    /// [NAIMS-ISSUE:AI-GRAM-A0] 이미 R8 이어도 AI 컬럼이 요구하는 형은 "A0" = R10(프레임 TS 없음)이다.
    ///   12-14 이후 A0 본문은 프레임당 float[bin] 뿐이고 S0·L0 는 [TS16+float] 이라, 태그만 고쳐 쓰면
    ///   프레임이 16B 씩 밀려 그려진다(오류 없음). 그래서 <see cref="GramConverter.ToArR10"/> 으로 TS16 을 벗긴다.
    /// </summary>
    private byte[] PassThroughR8(string gPath, string gramName, bool isAi)
    {
        var r8Bytes = File.ReadAllBytes(gPath);
        if (isAi)
        {
            var r10 = GramConverter.ToArR10(r8Bytes);
            if (!ReferenceEquals(r10, r8Bytes))
            {
                r8Bytes = r10;
                WarnOnce(ref _aiTagRewriteLogged,
                    $"  · AI 스니펫 그램을 A0(R10, 프레임 TS 없음)으로 다시 씀 (예: {gramName})");
            }
            else if (!IsA0(r8Bytes))
            {
                // 해석할 수 없는 R8(헤더 불량 등) — 예전처럼 태그만 고친다.
                r8Bytes = (byte[])r8Bytes.Clone();
                r8Bytes[0] = (byte)'A';
                r8Bytes[1] = (byte)'0';
                WarnOnce(ref _aiTagRewriteLogged,
                    $"  · AI 스니펫 그램 태그를 'A0' 로 교정 — 본문은 해석하지 못해 그대로 (예: {gramName})");
            }
        }
        _gramPassthrough = r8Bytes;   // 이미 R8 — 제 시각을 갖고 있으니 손대지 않는다
        return r8Bytes;
    }

    /// <summary>
    /// GRAM_FILE 컬럼(파일 캐시 분).
    /// [NAIMS-ISSUE:AI-GRAM-R8] AI 스니펫(STD_AI_SNIPPET.GRAM_FILE)은 NB 와 규약이 다르다.
    ///   NB  : NAIMS-II NBSnippet.LoadSnippetInfo 가 blob 전체를 float[] 로 BlockCopy
    ///         (byteSnippetData.Length / 4) → 순수 float, 헤더 금지. 66B 를 붙이면 길이가
    ///         4의 배수가 아니라 BlockCopy 가 범위를 넘는다.
    ///   AI  : AR 그램 정본 = R8 66B("A0") 헤더 포함 바이너리 (ArGramCodec.Serialize)
    ///   예전에는 둘 다 순수 float 을 넣어, AI 쪽이 R8 로 적재되지 않았다.
    /// </summary>
    private void PutGramFile(Dictionary<string, object?> c, bool isAi, byte[] r8Bytes, LegacyGrm? legacy, string gramName)
    {
        if (isAi)
        {
            _aiGramEmpty = r8Bytes.Length == 0;
            if (r8Bytes.Length == 0 && !_emptyOnMissing)
                throw new InvalidDataException(
                    $"AI 스니펫 그램(R8 66B) 생성 실패: {gramName} — GRAM_FILE 은 NOT NULL 이라 적재할 수 없음");
            Put(c, "GRAM_FILE", r8Bytes);
        }
        else if (legacy is { Ok: true } && legacy.Amplitude.Length > 0)
        {
            var ampBytes = new byte[(long)legacy.Amplitude.Length * sizeof(float)];
            Buffer.BlockCopy(legacy.Amplitude, 0, ampBytes, 0, ampBytes.Length);
            Put(c, "GRAM_FILE", ampBytes);
        }
        else if (_emptyOnMissing)
        {
            Put(c, "GRAM_FILE", Array.Empty<byte>());
        }
    }

    /// <summary>그램 헤더 산출값(BIN_NUM · FRAME_NUM · FREQ_* · RESOLUTION · GRAM_TYPE).</summary>
    private void PutGramHeader(
        Dictionary<string, object?> c, LegacyGrm? legacy, GramConverter.ConvertResult? gram, string gramName)
    {
        if (legacy is not { Ok: true })
        {
            // [NAIMS-ISSUE:EMPTY-ON-MISSING] 그램이 없으면 그램에서 나오던 NOT NULL 컬럼을
            //   여기서 전부 채워야 한다 — 안 채우면 'NOTNULL-값없음' 으로 그 행이 또 스킵된다.
            //   FRAME_NUM=0 · 빈 blob 은 서로 정합한다(0프레임 × 1601빈 = 0바이트).
            Put(c, "BIN_NUM", 1601);   // 표준 빈 수
            Put(c, "GRAM_TYPE", 101);  // NOT NULL 방어 기본값
            if (_emptyOnMissing)
            {
                Put(c, "FRAME_NUM", 0);
                Put(c, "FREQ_MIN", 0f);
                Put(c, "FREQ_MAX", 0f);
                Put(c, "RESOLUTION", 0f);
            }
            return;
        }

        Put(c, "BIN_NUM", legacy.BinCount > 0 ? legacy.BinCount : 1601);
        Put(c, "FRAME_NUM", legacy.FrameCount);
        PutGramFrequencies(c, legacy, gramName);

        // [NAIMS-ISSUE:GRAM-TYPE] NOT NULL 방어·태그 미매핑 시 기본값
        // GRAM_TYPE 은 타겟 NOT NULL. 레거시 태그가 매핑표에 없으면(예: 소문자/변형)
        // 변환기가 만든 R8 태그(L0/D0/V1~4 — 항상 유효)로 재산출하고, 그래도 없으면 L(101).
        int gt = MigrationRules.GramTypeCode(legacy.GramTag)
               ?? (gram != null ? MigrationRules.GramTypeCode(gram.Tag) : null)
               ?? 101;
        Put(c, "GRAM_TYPE", gt);
    }

    /// <summary>
    /// [NAIMS-ISSUE:RAWFLOAT-FREQ] 헤더 없는 그램(RawFloat)은 StartFreq/EndFreq/Resolution 이
    /// 전부 0 이다. 0 을 그대로 기록하면 FREQ_MIN/MAX·RESOLUTION 을 0 으로 덮어쓰므로,
    /// 헤더가 실제 값을 가질 때만 기록하고 아니면 컬럼을 생략해 DB 기본 경로를 유지한다.
    /// (GramConverter 의 "주파수·시각 정보는 DB에서 채워야 함" 주석과 정합)
    /// </summary>
    private void PutGramFrequencies(Dictionary<string, object?> c, LegacyGrm legacy, string gramName)
    {
        if (legacy.Kind != LegacyGrmKind.RawFloat)
        {
            Put(c, "FREQ_MIN", legacy.StartFreq);
            Put(c, "FREQ_MAX", legacy.EndFreq);
            // 레거시 Resolution 이 비어 있으면 GramConverter 와 같은 식으로 범위에서 산출
            float res = legacy.Resolution > 0
                ? legacy.Resolution
                : (legacy.BinCount > 1 && legacy.EndFreq > legacy.StartFreq
                    ? (legacy.EndFreq - legacy.StartFreq) / (legacy.BinCount - 1)
                    : 0f);
            if (res > 0) Put(c, "RESOLUTION", res);
        }
        else if (!_rawFloatNoticeLogged)
        {
            _rawFloatNoticeLogged = true;
            _log($"  · 헤더 없는 그램(원시 float) 감지 (예: {gramName}) — " +
                 "FREQ_MIN/MAX·RESOLUTION 은 기록하지 않음(DB 기본 경로 유지)");
        }
    }

    /// <summary>
    /// TR 전용: SPECTROGRAM 산출값.
    /// [NAIMS-ISSUE:TR-SPECTROGRAM] 예전에는 빈 byte[] 와 -1 을 넣어, NOT NULL 을 형식만
    ///   맞춘 가짜 값이 적재됐다(기준식별에서 열리지 않음). 이제 원음 WAV 에서 실제로 생성한다.
    ///   소스 TR_SNIPPET 은 .grm 이 없고 .wav 만 있으므로 생성이 유일한 경로다.
    /// </summary>
    private void PutTrSpectrogram(Dictionary<string, object?> c, string audioName)
    {
        if (_audioPath.Length == 0 && _emptyOnMissing)
        {
            // 원음이 없으면 스펙트로그램을 만들 근거가 없다. 지어내지 않고 비운다.
            Put(c, "SPECTROGRAM_START_FREQ", 0f);
            Put(c, "SPECTROGRAM_END_FREQ", 0f);
            Put(c, "SPECTROGRAM_FRAME_PER_SEC", 0f);
            Put(c, "BIN_NUM", 0);
            Put(c, "FRAME_NUM", 0);
            return;   // SPECTROGRAM_DATA 는 행 파생 경로가 빈 배열을 돌려준다
        }
        if (_audioPath.Length == 0)
            throw new InvalidDataException(
                "TR 스니펫 스펙트로그램 생성 불가: AUDIO_FILENAME 이 비어 원음 WAV 가 없음 " +
                "(SPECTROGRAM_DATA 는 NOT NULL)");

        if (!_spectroNoticeLogged)
        {
            _spectroNoticeLogged = true;
            _log($"  · TR 스펙트로그램 생성기: {_spectro.Name}");
        }

        var sp = _spectro.Generate(_audioPath);
        if (sp.IsEmpty)
            throw new InvalidDataException(
                $"TR 스니펫 스펙트로그램 생성 실패: {audioName} — 프레임을 만들 수 없음(원음이 너무 짧음)");

        // [NAIMS-ISSUE:TR-SPECTROGRAM] blob 은 순수 float 이 아니라 S0(R8 66B) 자기기술 포맷이다.
        //   전시 측(AIATUSW SpectrogramS0Codec.TryDeserialize)이 선두 2바이트를 "S0" 로 검사하므로
        //   float 만 넣으면 열리지 않는다.
        // blob 은 여기서 만들지 않는다 — 시각이 행의 DET_DATE 파생이라 TryRowDerived 담당.
        _trSpectro = sp;
        Put(c, "SPECTROGRAM_START_FREQ", sp.StartFreq);
        Put(c, "SPECTROGRAM_END_FREQ", sp.EndFreq);
        Put(c, "SPECTROGRAM_FRAME_PER_SEC", sp.FramePerSec);
        Put(c, "BIN_NUM", sp.BinCount);
        Put(c, "FRAME_NUM", sp.FrameCount);
    }
}
