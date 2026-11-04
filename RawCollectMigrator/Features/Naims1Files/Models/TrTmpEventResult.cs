namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 확정 결과 파일(tr_식별결과.tmp)의 이벤트. 확정된 세그먼트만 기록된다.</summary>
public sealed class TrTmpEventResult
{
    public int EventId { get; set; }
    public int ConfirmedCount { get; set; }
    public int SegmentCount { get; set; }
    public List<TrTmpSegmentResult> Segments { get; } = new();
}
