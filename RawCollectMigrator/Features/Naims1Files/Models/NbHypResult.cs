namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>협대역 식별결과(.cla) 가설 한 줄(352바이트).</summary>
public sealed class NbHypResult
{
    public int HypNumber { get; set; }
    public string ClassName { get; set; } = "";
    public string ClassEName { get; set; } = "";
    public string VesselName { get; set; } = "";
    public string VesselEName { get; set; } = "";
    public float Score { get; set; }
    public float Speed { get; set; }
    public float MatchingRate { get; set; }
    /// <summary>탐지 해역 위도(원문)</summary>
    public string Latitude { get; set; } = "";
    /// <summary>탐지 해역 경도(원문)</summary>
    public string Longitude { get; set; } = "";
    public float Distance { get; set; }
    public int BladeNum { get; set; }
    public string Comment { get; set; } = "";
    public int GramSnippetCount { get; set; }
    public int AudioSnippetCount { get; set; }
    public byte AppliedState { get; set; }
    public string DbAppliedDate { get; set; } = "";
}
