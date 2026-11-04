namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 확정 결과(.tmp) 후보. C++ AI_RESULT_CANDIDATE.</summary>
public sealed class AiTmpCandidate
{
    public int DbPulseId { get; set; }
    public string PulseName { get; set; } = "";
    public string SonarName { get; set; } = "";
    public double Score { get; set; }
    public int Rank { get; set; }
    public int SegmentCount { get; set; }
    public bool IsSelected { get; set; }
    public List<AiTmpSegmentResult> Segments { get; } = new();
}
