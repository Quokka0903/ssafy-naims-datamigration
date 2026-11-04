namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>버니어 대역 하나.</summary>
public sealed class NbVernierParameter
{
    public double VernierBand { get; set; }
    public double CenterFreq { get; set; }
    public double StartFreq { get; set; }
    public double EndFreq { get; set; }
}
