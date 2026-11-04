namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 펄스 고유 값.</summary>
public sealed class AiPulseDetail
{
    /// <summary>C++ lPID</summary>
    public long PulseId { get; set; }
    public long PulseLength { get; set; }
    public long Pri { get; set; }
    public string TrmMode { get; set; } = "";
    public double Spl { get; set; }
    public string PulseModulation { get; set; } = "";
    /// <summary>C++ nSegmentNum</summary>
    public int SegmentCount { get; set; }
}
