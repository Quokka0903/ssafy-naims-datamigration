namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 식별결과의 펄스와 그 세그먼트.</summary>
public sealed class AiPulseResult
{
    public AiPulseInfo Pulse { get; } = new();
    public List<AiSegmentResult> Segments { get; } = new();
}
