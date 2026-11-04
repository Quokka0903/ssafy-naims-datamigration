namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>환경 점검 결과.</summary>
public sealed class PreflightReport
{
    public bool SourceOk { get; set; }
    public string SourceMsg { get; set; } = "";
    public bool TargetOk { get; set; }
    public string TargetMsg { get; set; } = "";

    public DecryptMode DecryptMode { get; set; }
    public bool CanDecrypt { get; set; }
    public string DecryptMsg { get; set; } = "";
    public List<string> EncryptedBlocked { get; } = new();

    public List<(string Root, bool Ok, int Files)> Roots { get; } = new();
    public List<(string Table, int Referenced, int Found)> Snippets { get; } = new();

    /// <summary>타겟 스키마 세대(실측). 섞여 있으면 <see cref="GenerationOk"/> 가 false 다.</summary>
    public SchemaGeneration? Generation { get; set; }
    public bool GenerationOk { get; set; }
    public string GenerationMsg { get; set; } = "";
    public List<GenerationProbeResult> GenerationProbes { get; } = new();

    /// <summary>암호화 이관까지 전부 가능한 상태인지.
    /// Referenced &lt; 0 은 스니펫 참조 조회 자체가 실패한 것(= "참조 0건 통과" 오판 방지) — 준비 미완으로 본다.</summary>
    public bool FullyReady =>
        SourceOk && TargetOk && CanDecrypt && GenerationOk
        && Roots.All(r => r.Ok)
        && Snippets.All(s => s.Referenced >= 0 && (s.Referenced == 0 || s.Found > 0));
}
