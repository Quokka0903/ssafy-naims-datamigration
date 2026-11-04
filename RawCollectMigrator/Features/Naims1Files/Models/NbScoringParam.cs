namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 식별 파라미터(식별파라미터.dat) 한 건.</summary>
public sealed class NbScoringParam
{
    public int Hyp { get; set; }
    public string ShipSub { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string VesselName { get; set; } = "";
    public string DetPlatform { get; set; } = "";
    public string SpeedLow { get; set; } = "";
    public string SpeedHigh { get; set; } = "";
}
