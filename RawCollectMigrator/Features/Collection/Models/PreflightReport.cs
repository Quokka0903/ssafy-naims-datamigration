namespace RawCollectMigrator.Features.Collection.Models;

/// <summary>사전 점검 결과.</summary>
public sealed class PreflightReport
{
    public bool CanProceed { get; set; }
    public List<string> Ok { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();

    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var s in Ok)       sb.AppendLine("  ✓ " + s);
        foreach (var s in Warnings) sb.AppendLine("  ⚠ " + s);
        foreach (var s in Errors)   sb.AppendLine("  ✗ " + s);
        return sb.ToString();
    }
}
