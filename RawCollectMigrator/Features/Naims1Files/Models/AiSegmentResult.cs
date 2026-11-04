namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 식별결과(.cla) 펄스의 세그먼트 하나.</summary>
public sealed class AiSegmentResult
{
    /// <summary>C++ lSID</summary>
    public int SegmentId { get; set; }
    public double StartFreq { get; set; }
    public double EndFreq { get; set; }
    public long SegmentLength { get; set; }
    public string Modulation { get; set; } = "";
    public double Score { get; set; }
    public byte AppliedState { get; set; }
    public int DbApplyId { get; set; }
}
