namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>AI 식별결과(.cla) 펄스 한 줄.</summary>
public sealed class AiPulseInfo
{
    public AiPulseDetail Detail { get; } = new();
    public string SonarName { get; set; } = "";
    public string PulseName { get; set; } = "";
    public double Score { get; set; }
    public string GramSnippetFileName { get; set; } = "";
    public string AudioSnippetFileName { get; set; } = "";
    public string Comment { get; set; } = "";
    /// <summary>탐지 해역 위도(원문)</summary>
    public string Latitude { get; set; } = "";
    /// <summary>탐지 해역 경도(원문)</summary>
    public string Longitude { get; set; } = "";
    public double Distance { get; set; }
    public int GramSnippetCount { get; set; }
    public int AudioSnippetCount { get; set; }
    public byte AppliedState { get; set; }
    public int DbApplyId { get; set; }
    public string DbAppliedDate { get; set; } = "";
    public byte SnippetAppliedState { get; set; }
}
