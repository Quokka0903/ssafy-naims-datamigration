namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>DEMON 대역 하나.</summary>
public sealed class NbDemonParameter
{
    public double DemonBand { get; set; }
    public double CenterFreq { get; set; }
    public double StartFreq { get; set; }
    public double EndFreq { get; set; }
    public double DisplayBand { get; set; }
}
