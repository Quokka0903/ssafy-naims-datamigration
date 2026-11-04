namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 확정 결과(.tmp) 후보의 세그먼트. C++ AI_SEGMENT_RESULT(24바이트, double 앞 4바이트 정렬 채움).</summary>
public sealed class AiTmpSegmentResult
{
    public int DbSegmentId { get; set; }
    public int SegmentId { get; set; }
    public int Rank { get; set; }
    public double Score { get; set; }
}
