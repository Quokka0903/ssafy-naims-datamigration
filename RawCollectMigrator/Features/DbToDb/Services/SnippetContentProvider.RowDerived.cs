using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services.Spectrogram;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 행마다 달라지는 값(시각 · 그램 blob · 스펙트로그램 blob)과 AI 스펙트로그램 자식행.
public sealed partial class SnippetContentProvider
{

    // [NAIMS-ISSUE:SNIPPET-ABS-TIME]
    /// <summary>
    /// 스니펫의 <b>절대 시작 시각</b> = DET_DATE 의 <b>날짜</b> + A_START_TIME <b>초</b>.
    ///
    /// 예전에는 DET_DATE 만 썼다. 레거시 DET_DATE 에는 시:분:초가 없어(자정) 스니펫 시각이
    /// 전부 <c>00:00:00</c> 으로 들어갔다 — 실측: TR 스펙트로그램 축이 00:00:00~00:00:07.
    /// 하루 중 언제 잡힌 신호인지가 사라지면 시각축은 있으나 마나다.
    ///
    /// 단위 근거(AAS Library_AASBase/UtilTime.cpp):
    ///   · <c>ConvertSTimeToLong</c>   = 자정 이후 <b>밀리초</b> (시×3600000 + 분×60000 + 초×1000 + ms)
    ///   · <c>ConvertSTimeToSecond</c> = 자정 이후 <b>초</b>
    ///   · <c>ConvertLongToSTime2(lTime, y, m, d)</c> — 날짜 + 자정이후시간으로 절대시각을 되만드는 정본 방식
    /// TR_SNIPPET 실측값이 44035·63664 인데, 초로 읽어야 12:13:55·17:41:04 이 되고
    /// A_END−A_START = 4초로 스니펫 길이와 맞는다. 밀리초로 읽으면 0.004초라 7초짜리 원음과 모순이다.
    /// 그래서 <b>초</b> 다. (실행기의 A_START_MILLISEC 매핑이 ×1000 하는 것과도 일치한다.)
    /// </summary>
    private DateTime SnippetStart(IReadOnlyDictionary<string, object?> row)
    {
        var day = SnippetDate(row);

        // ① NDID — 원음 자체가 적어 둔 구간이다. 가장 구체적이고, 이 blob 이 실제로 담고 있는 소리의 시각이다.
        if (_ndid is { } nd)
        {
            if (nd.AbsoluteStart is { } abs) return abs;            // 날짜까지 들어 있으면 그대로
            if (nd.StartSecOfDay >= 0) return day.AddSeconds(nd.StartSecOfDay);
        }

        // ② DB 의 A_START_TIME(자정 이후 초). 사람이 운용하며 적어 넣은 값이다.
        //    int.MaxValue 는 레거시의 "값 없음" 센티넬이다.
        long sec = ToLong(row.GetValueOrDefault("A_START_TIME"));
        if (sec > 0 && sec < 24 * 60 * 60) return day.AddSeconds(sec);

        // ③ 그램 헤더(자정 이후 ms). 그램은 원음보다 넓은 구간일 수 있어 뒤에 둔다.
        if (_gramStartMs >= 0 && _gramStartMs < MsPerDayL) return day.AddMilliseconds(_gramStartMs);

        // ④ 날짜만 — 이때는 자정이 사실이다. 지어내지 않는다.
        return day;
    }

    // [NAIMS-ISSUE:SNIPPET-NO-DATE]
    /// <summary>
    /// 스니펫의 <b>날짜</b>를 정한다. 시각(NDID/A_START_TIME)과 달리 날짜는 어디에도 잘 없다.
    ///
    /// 실측 2026-08-20 — 레거시 DB 의 DET_DATE 대부분이 <b>자리표시자</b>다:
    ///   NB_SNIPPET 30행 중 29행이 1970-01-01 (00:00:00 15건 · 01:01:01 14건)
    ///   AI 10행 중 1건, TR 7행 중 3건도 1970-01-01 01:01:01
    /// 1970-01-01 은 <c>default(DateTime)</c>(0001-01-01)이 아니라서 그냥 두면 <b>유효한 날짜로 통과</b>하고,
    /// "1970-01-01 10:14:56" 같은 <b>지어낸 시각</b>이 만들어진다. 그래서 명시적으로 걸러낸다.
    ///
    /// 순서는 두 갈래뿐이다:
    ///   ① DET_DATE 가 자리표시자가 아니면 그것 — 운용자가 적은 탐지일이다.
    ///   ② 없으면 자리표시자를 <b>그대로 둔다</b>.
    ///
    /// bext OriginationDate 는 <b>쓰지 않는다</b>(2026-08-20 결정). 그건 파일을 <b>자른 날</b>이지
    /// 소리가 <b>잡힌 날</b>이 아니다 — OriginationTime 이 NDID 시각보다 항상 뒤이고,
    /// nb_33082886 은 17:46 녹음을 다음날 02:31 에 잘라 <b>날짜 자체가 다르다</b>.
    /// 대개 같은 날이라는 이유로 채워 넣으면, 맞을 때는 티가 안 나고 틀릴 때는 알아낼 방법이 없다.
    /// 모르는 것은 모르는 채로 두어야 "이 행은 날짜를 모른다" 를 나중에 가려낼 수 있다.
    /// </summary>
    private static DateTime SnippetDate(IReadOnlyDictionary<string, object?> row) =>
        row.GetValueOrDefault("DET_DATE") is DateTime d && !IsPlaceholderDate(d) ? d.Date : NoDate;

    private static bool IsPlaceholderDate(DateTime d) =>
        d == default || d.Year <= 1970;

    /// <summary>
    /// 스니펫 길이(초). 원음이 있으면 <b>실제 wav 길이</b>, 없으면 A_END−A_START(초).
    /// 원음을 우선하는 이유 — 길이는 파일에 실측으로 들어 있고, DB 값은 사람이 적은 값이다.
    /// </summary>
    private double SnippetLengthSec(IReadOnlyDictionary<string, object?> row)
    {
        if (_wav.IsValid && _wav.AudioLengthSec > 0) return _wav.AudioLengthSec;
        if (_ndid is { } nd && nd.EndSecOfDay > nd.StartSecOfDay && nd.StartSecOfDay >= 0)
            return nd.EndSecOfDay - nd.StartSecOfDay;
        if (_gramStartMs >= 0 && _gramEndMs > _gramStartMs) return (_gramEndMs - _gramStartMs) / 1000.0;
        long a = ToLong(row.GetValueOrDefault("A_START_TIME"));
        long b = ToLong(row.GetValueOrDefault("A_END_TIME"));
        double d = b - a;
        return d > 0 && d < 24 * 60 * 60 ? d : 0;
    }

    // [찾기:음원구간] [NAIMS-ISSUE:SNIPPET-ABS-TIME]
    /// <summary>
    /// 이 행에 <b>음원 구간</b>이라고 말할 수 있는 근거가 있는가 — 원음 wav 또는 NDID 구간.
    ///
    /// <para>타겟 <c>A_START/END_DATETIME</c>(AI·TR 은 <c>*_KST</c>)은 <b>음원 구간의 절대 시각</b>이다.
    /// 클라이언트 쪽 정의가 분명하다(260128_svn <c>Model/StdClassfDB/NBSnippet.cs</c>):
    /// <c>StartOffsetMilliseconds = round((A_START_DATETIME − SNIPPET_START_DATETIME).TotalMilliseconds)</c>
    /// — 즉 기준점이 같은 행의 <c>SNIPPET_START_DATETIME</c> 이고, 저 열은 그 기준점 + 상대 ms 다.</para>
    ///
    /// <para><b>레거시 행은 구간이 하나뿐이다.</b> AAS 는 NDID <c>factchunk.start_time</c> 을 DB
    /// <c>a_start_time</c> 에 <b>그대로</b> 옮긴다(<c>ModelDBManage.cpp:1246</c>) — 음원 구간의 시작이
    /// 곧 스니펫의 시작이다. 그래서 상대 offset 은 0 이고 절대 시각은 스니펫 시각과 같다.
    /// 이것이 D1-b(옛 <c>*_MILLISEC</c> 에 무엇을 넣나)의 답이기도 하다: ×1000 은 애초에 틀렸고,
    /// 넣을 값은 "스니펫 시작 기준 0" 이었다.</para>
    ///
    /// <para>신규 <c>NAIMS1_AUDIO_START_MS</c>/<c>_END_MS</c> 는 <b>비워 둔다</b>(nullable).
    /// 클라이언트 주석이 "원음 좌표가 <b>없는</b> 기존 자료는 null 로 유지한다" 고 정의한 열이고,
    /// 레거시는 그램 구간과 음원 구간이 같아 <b>독립 좌표가 없다</b>. 0 을 넣으면 "좌표가 있다" 는
    /// 거짓말이 된다. <c>A_*_MILLISEC_FOR_NAIMS1</c> 는 NOT NULL·DEFAULT 0 이고 구간이 하나뿐이라
    /// 0 이 사실이므로 그대로 둔다.</para>
    /// </summary>
    private bool HasAudioRegion => _wav.IsValid || _ndid is not null;

    /// <summary>
    /// [찾기:음원구간] 음원 구간 시각 열의 값. 구간이 하나뿐이라 스니펫 시각과 같은 값이다
    /// (근거는 <see cref="HasAudioRegion"/>). 음원 근거가 없으면 채우지 않는다 — 전부 nullable 이라
    /// NULL 로 남고, 그것이 "모른다" 의 정직한 표현이다(클라이언트도 NULL 을 미설정으로 읽는다).
    /// </summary>
    private bool TryAudioRegionTime(string name, IReadOnlyDictionary<string, object?> row, out object? value)
    {
        value = null;
        if (!HasAudioRegion) return false;

        var start = SnippetStart(row);
        value = SnippetAudioRegion.IsStart(name) ? start : start.AddSeconds(SnippetLengthSec(row));
        return true;
    }

    // [NAIMS-ISSUE:SNIPPET-ABS-TIME]
    /// <summary>
    /// 이 행의 그램 blob(R8 66B)을 만든다. 헤더에 시각이 없으면 <b>행의 시각</b>을 넣는다.
    /// 이미 R8 인 파일은 제 시각을 갖고 있으므로 그대로 통과시킨다.
    /// </summary>
    private byte[] BuildGramBlob(IReadOnlyDictionary<string, object?> row, bool isAi, out string? error)
    {
        error = null;
        if (_gramPassthrough.Length > 0) return _gramPassthrough;
        if (_gramLegacy is not { Ok: true } g || g.Amplitude.Length == 0) return Array.Empty<byte>();

        var start = SnippetStart(row);
        var end = start.AddSeconds(SnippetLengthSec(row));

        var r = GramConverter.ToR8(g, null, forceTag: isAi ? "A0" : null,
                                   fallbackStart: start, fallbackEnd: end);
        if (r is not { Ok: true })
        {
            error = $"그램 R8 변환 실패: {r?.Message ?? "변환 불가"}";
            return Array.Empty<byte>();
        }
        if (!isAi && !VerifyNbR8(r.Data, r.FrameCount, r.BinCount))
        {
            error = "협대역 그램 R8 변환 검증 실패(본문 길이 불일치)";
            return Array.Empty<byte>();
        }
        return r.Data;
    }

    // [NAIMS-ISSUE:NB-GRAM-R8]
    /// <summary>
    /// 만든 66B 바이트를 <b>정본 파서와 같은 방식으로</b> 되읽어 본다.
    ///
    /// 정본 마이그레이터(R8SnippetMigrator)도 "변환 후 즉시 66B 재파싱에 성공한 행만" 갱신한다.
    /// 길이가 어긋나면 NbGrmFileParser 의 TryDetectLayout 이 실패해 <조용히 구 raw-float 폴백>으로
    /// 떨어진다 — 화면에는 뭔가 그려지므로 사람은 정상이라고 믿는다. 그래서 여기서 먼저 막는다.
    /// 검사는 파서와 같은 계산이다: 본문 = 프레임수 × (TS16 + float[bin]).
    /// </summary>
    private static bool VerifyNbR8(byte[] data, int frames, int bins)
    {
        if (data == null || frames <= 0 || bins <= 0) return false;
        if (data.Length < GramHeader66.TotalSize) return false;
        long body = data.Length - GramHeader66.TotalSize;
        long expect = (long)frames * (GramHeader66.TimestampSize + (long)bins * sizeof(float));
        if (body != expect) return false;
        var h = GramHeader66.TryRead(data);
        return h != null && h.FrameCount == frames;
    }

    /// <summary>행마다 달라지는 입력(DET_DATE/NO_FRAME)에서 파생되는 값을 계산한다.</summary>
    private bool TryRowDerived(string target, string name,
        IReadOnlyDictionary<string, object?> row, out object? value)
    {
        value = null;
        DateTime start = SnippetStart(row);

        switch (name.ToUpperInvariant())
        {
            // 원음이 없으면 길이를 모른다 → 시작=끝(길이 0)으로 두되 컬럼은 채운다(NOT NULL).
            case "SNIPPET_START_DATETIME":
                if (!_wav.IsValid && !_emptyOnMissing) return false;
                value = start;
                return true;

            case "SNIPPET_END_DATETIME":
                if (!_wav.IsValid && !_emptyOnMissing) return false;
                value = start.AddSeconds(SnippetLengthSec(row));
                return true;


            case "CLASSIFI_NB_GRAM_SNIPPET_FILE":
            case "GRAM_FILE":
                value = GramBlobForRow(name, row);
                return true;

            case "SPECTROGRAM_DATA":
                return TryTrSpectrogramBlob(target, start, row, out value);

            case "SPECTROGRAM_FRAME_PER_SEC":
                // TR 전용 — 다른 테이블이면 기존처럼 생략
                if (!target.Equals("STD_TR_SNIPPET", StringComparison.OrdinalIgnoreCase)) return false;
                value = _wav.IsValid && _wav.AudioLengthSec > 0
                    ? ToInt(row.GetValueOrDefault("NO_FRAME")) / Math.Max(_wav.AudioLengthSec, 0.001f)
                    : 0f;
                return true;
        }
        return false;
    }

    /// <summary>그램 blob(NB 순수 float / AI R8 "A0"). 비었고 빈 값 적재가 꺼져 있으면 사유와 함께 실패.</summary>
    private object GramBlobForRow(string name, IReadOnlyDictionary<string, object?> row)
    {
        bool ai = name.Equals("GRAM_FILE", StringComparison.OrdinalIgnoreCase);
        var value = BuildGramBlob(row, ai, out string? why);
        if (value is byte[] { Length: 0 } && !_emptyOnMissing && why != null)
            throw new InvalidDataException(why);
        return value;
    }

    /// <summary>TR 전용 스펙트로그램 blob(S0). 시각은 이 행의 DET_DATE 기준 — AI 스펙트로그램과 같은 규약.</summary>
    private bool TryTrSpectrogramBlob(
        string target, DateTime start, IReadOnlyDictionary<string, object?> row, out object? value)
    {
        value = null;
        if (!target.Equals("STD_TR_SNIPPET", StringComparison.OrdinalIgnoreCase)) return false;
        if (_trSpectro is not { } trSp)
        {
            if (!_emptyOnMissing) return false;
            value = Array.Empty<byte>();
            return true;
        }
        var spStart = DateTime.SpecifyKind(start, DateTimeKind.Utc);
        var spEnd = spStart.AddSeconds(SnippetLengthSec(row));
        value = SpectrogramS0Codec.Serialize(trSp, spStart, spEnd);
        return true;
    }

    // [찾기:스펙트로그램] [NAIMS-ISSUE:DERIVED-CHILD]
    /// <summary>
    /// STD_AI_SPECTROGRAM 자식행의 컬럼값을 만든다(부모 STD_AI_SNIPPET INSERT 직후 호출).
    ///
    /// 레거시에는 스펙트로그램이 없다. 현행 체계는 정밀신호처리 때 서버가 만든 전체 스펙트로그램에서
    /// 스니펫 구간을 발췌해 쓰지만(PREC_SS_SPECTROGRAM → 그대로 이전), 레거시 이관에는 그 원본이
    /// 없으므로 <b>스니펫 원음(.wav) 자체가 이미 발췌본</b>이라는 점을 이용해 거기서 생성한다.
    /// (사용자 확정: 레거시 이관은 이 방식. 현행 파이프라인이 붙이는 ±0.5초 패딩만큼 구간이 짧다.)
    ///
    /// blob 은 순수 float 이 아니라 S0(R8 66B) 자기기술 포맷이어야 전시 측이 읽는다.
    /// </summary>
    /// <returns>컬럼→값 사전. 원음이 없어 만들 수 없으면 null.</returns>
    public Dictionary<string, object?>? BuildAiSpectrogramRow(
        IReadOnlyDictionary<string, object?> row, DateTime chngDateTime)
    {
        if (_audioPath.Length == 0) return null;
        if (_aiGramEmpty) return null;   // 위 주석 참조 — 반쪽짜리 자식행이 전시를 터뜨린다

        if (!_spectroNoticeLogged)
        {
            _spectroNoticeLogged = true;
            _log($"  · 스펙트로그램 생성기: {_spectro.Name}");
        }

        var sp = _spectro.Generate(_audioPath);
        if (sp.IsEmpty) return null;

        // [찾기:그램시각] 그램 구간 시각은 TR 스펙트로그램(TryTrSpectrogramBlob)과 <b>같은 길</b>로 정한다 —
        //   SnippetStart(NDID → DET_DATE 의 날짜(자리표시자 거름) + A_START_TIME → 그램 헤더)와 SnippetLengthSec.
        //   종전에는 DET_DATE 를 거름 없이 썼고(1970-01-01 자리표시자가 그대로 시각이 됐다) 없으면 DateTime.UtcNow
        //   (이관한 순간)를 넣었다 — 없는 시각을 지어낸 것이다. 2026-12-01 사용자 결정 「TR 과 같게」.
        var start = DateTime.SpecifyKind(SnippetStart(row), DateTimeKind.Utc);
        var end = start.AddSeconds(SnippetLengthSec(row));

        double binRes = sp.BinCount > 1 ? (sp.EndFreq - sp.StartFreq) / (sp.BinCount - 1) : 0.0;

        return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["FRAME_NUM"]    = sp.FrameCount,
            ["BIN_RES"]      = (float)binRes,
            ["START_FREQ"]   = sp.StartFreq,
            ["END_FREQ"]     = sp.EndFreq,
            ["CHNG_DATETIME"] = chngDateTime,
            ["IS_TRAINING"]  = 0,
            ["GRAM_DATA"]    = SpectrogramS0Codec.Serialize(sp, start, end),
        };
    }
}
