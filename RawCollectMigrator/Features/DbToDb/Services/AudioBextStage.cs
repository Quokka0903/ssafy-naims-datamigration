namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:bext보정] [NAIMS-ISSUE:WAV-BEXT] (사용자 승인 2026-12-14, NEEDS_DECISION D8)
/// <summary>
/// 스니펫 원음 blob 에 <see cref="WavBextRewriter"/> 를 적용하고 결과를 집계·로그로 남긴다.
/// (SnippetContentProvider 의 순환 복잡성 한도 때문에 별도 클래스로 뺐다.)
/// </summary>
public sealed class AudioBextStage
{
    private const int LogLimit = 5;

    private readonly Action<string> _log;
    private int _rewritten, _inserted, _noTime, _failed, _sizesFixed;

    public AudioBextStage(Action<string> log) => _log = log;

    /// <summary>집계 한 줄(0 건이면 빈 문자열). 호출부가 실행 끝에 로그로 남긴다.</summary>
    public string Summary =>
        _rewritten + _inserted + _noTime + _failed + _sizesFixed == 0
            ? ""
            : $"원음 bext 보정: 다시 씀 {_rewritten}, 새로 만듦 {_inserted}, " +
              $"시각 모름(그대로) {_noTime}, 헤더 이상(그대로) {_failed}, 크기 필드 보정 {_sizesFixed}";

    public static bool IsAudioColumn(string name) =>
        name.Equals("CLASSIFI_NB_AUDIO_SNIPPET_FILE", StringComparison.OrdinalIgnoreCase)
        || name.Equals("AUDIO_FILE", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// bext 에 쓸 <b>음향 시각을 확정할 수 있는가</b> — <c>SnippetStart</c> 와 같은 순서(NDID → A_START_TIME → 그램 헤더)이되
    /// 「날짜만(자정)」 폴백은 인정하지 않는다. 그건 시각을 모르는 것이지 자정이 사실인 것이 아니다.
    /// 탐지일이 자리표시자(1970)인데 NDID 가 시각만 갖고 있으면 날짜를 지어내지 않고 false 다.
    /// <paramref name="micros"/> 는 NDID 시작 시각의 초 미만(마이크로초)으로, NDID 를 쓴 경우에만 값이 있다.
    /// </summary>
    public static bool IsStartKnown(bool dayKnown, NdidChunk.Times? ndid, long aStartTimeSec, long gramStartMs,
                                    long msPerDay, out int micros)
    {
        micros = 0;
        if (ndid is { } nd)
        {
            bool usable = nd.AbsoluteStart is not null || (nd.StartSecOfDay >= 0 && dayKnown);
            if (usable) { micros = nd.StartMicros; return true; }
        }
        if (!dayKnown) return false;
        if (aStartTimeSec > 0 && aStartTimeSec < 24 * 60 * 60) return true;
        return gramStartMs >= 0 && gramStartMs < msPerDay;
    }

    /// <summary>원음 한 건에 적용한다. <paramref name="kst"/> 가 null 이면 시각을 모르는 것이라 bext 는 그대로 둔다.</summary>
    public byte[] Apply(byte[] raw, string name, DateTime? kst, int micros)
    {
        if (raw.Length == 0) return raw;

        var r = WavBextRewriter.Fix(raw, kst, micros);

        if (r.Note != null) Note(ref _failed, $"원음 헤더를 고치지 못함({r.Note}): {name}");
        if (kst == null) Note(ref _noTime, $"원음 bext 미보정 — 탐지일/시각을 몰라 원본 그대로({name})");
        if (r.Bext == WavBextRewriter.BextAction.Rewritten) _rewritten++;
        if (r.Bext == WavBextRewriter.BextAction.Inserted) _inserted++;
        if (r.SizesFixed) Note(ref _sizesFixed, $"원음 RIFF/data 크기 필드를 실제 길이에 맞춤: {name}");
        return r.Data;
    }

    private void Note(ref int counter, string message)
    {
        if (counter++ < LogLimit) _log("  · " + message);
    }
}
