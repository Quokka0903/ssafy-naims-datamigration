namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 식별결과 파일(tr_식별결과.cla).</summary>
public sealed class TrClassificationResult
{
    public ClassificationFileHeader Header { get; } = new();
    public DetectArea Area { get; } = new();
    public List<TrSegmentResult> Segments { get; } = new();
}
