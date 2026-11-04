namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 특징(.fea) 한 줄(893바이트).</summary>
public sealed class NbFeature
{
    public int FeatureNumber { get; set; }
    public int StartTime { get; set; }
    public int EndTime { get; set; }
    public double StartFreq { get; set; }
    public double EndFreq { get; set; }
    public double CenterFreq { get; set; }
    public double FundamentalFreq { get; set; }
    public double Resolution { get; set; }
    public string Stable { get; set; } = "";
    public int LineWidth { get; set; }
    public byte LineType { get; set; }
    public string HarmonicList { get; set; } = "";
    public string NoiseSource { get; set; } = "";
    public string NoiseSource2 { get; set; } = "";
    public string Gram { get; set; } = "";
    public double SourceLevel { get; set; }
    public string Cpa { get; set; } = "";
    public int Hypersis { get; set; }
    public string Comment { get; set; } = "";
    public string GramFileName { get; set; } = "";
    public string AudioFileName { get; set; } = "";
    public double Speed { get; set; }
    public double Score { get; set; }
    public byte AppliedState { get; set; }
    public int DbApplyId { get; set; }
    public byte GramAppliedState { get; set; }
}
