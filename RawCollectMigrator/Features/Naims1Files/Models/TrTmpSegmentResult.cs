namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 확정 결과(.tmp) 세그먼트. C++ TR_SEGMENT_RESULT(636바이트).</summary>
public sealed class TrTmpSegmentResult
{
    public int SegmentId { get; set; }
    /// <summary>확정 항목: 1~8 = 후보 번호, -1 = UNKNOWN, -2 = 운용자 확정</summary>
    public int ConfirmedItem { get; set; }
    public string SourceName { get; set; } = "";
    public byte Type { get; set; }
    public string Comment { get; set; } = "";
    public float MatchRate { get; set; }
    public string AudioSnippetFileName { get; set; } = "";
    public bool IsMergedCls { get; set; }
    /// <summary>확정 항목(ConfirmedItem 이 1~8 일 때만)</summary>
    public TrResultItem? ConfirmedResultItem { get; set; }
}
