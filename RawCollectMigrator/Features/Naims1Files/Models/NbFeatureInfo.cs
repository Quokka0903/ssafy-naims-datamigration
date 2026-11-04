namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 특징 파일(nb_식별결과.fea).</summary>
public sealed class NbFeatureInfo
{
    public ClassificationFileHeader Header { get; } = new();
    /// <summary>파일이 밝힌 줄 수</summary>
    public int Count { get; set; }
    public List<NbFeature> Features { get; } = new();
}
