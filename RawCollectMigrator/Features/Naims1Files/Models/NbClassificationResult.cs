namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 식별결과 파일(nb_식별결과.cla).</summary>
public sealed class NbClassificationResult
{
    public ClassificationFileHeader Header { get; } = new();
    /// <summary>파일이 밝힌 줄 수</summary>
    public int Count { get; set; }
    public List<NbHypResult> Hypotheses { get; } = new();
}
