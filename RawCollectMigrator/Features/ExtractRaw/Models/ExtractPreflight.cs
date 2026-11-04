namespace RawCollectMigrator.Features.ExtractRaw.Models;

public sealed class ExtractPreflight
{
    public bool CanProceed { get; set; }
    public List<string> Ok { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Errors { get; } = new();

    /// <summary>Ok(✓)/Warnings(⚠)/Errors(✗) 항목을 사람이 읽을 수 있는 여러 줄 리포트로 만든다.</summary>
    /// <returns>기호 접두어가 붙은 줄바꿈 구분 텍스트.</returns>
    public string ToText()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var s in Ok)       sb.AppendLine("  ✓ " + s);
        foreach (var s in Warnings) sb.AppendLine("  ⚠ " + s);
        foreach (var s in Errors)   sb.AppendLine("  ✗ " + s);
        return sb.ToString();
    }
}
