namespace RawCollectMigrator.Features.ExtractRaw.Models;

public sealed class ExtractProgress
{
    public int Total { get; set; }
    public int Done { get; set; }
    public string CurrentItem { get; set; } = "";
    public string Phase { get; set; } = "";
}
