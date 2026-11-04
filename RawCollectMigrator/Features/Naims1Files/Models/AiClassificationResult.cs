namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 식별결과 파일(ai_식별결과.cla).</summary>
public sealed class AiClassificationResult
{
    public ClassificationFileHeader Header { get; } = new();
    public List<AiPulseResult> Pulses { get; } = new();
}
