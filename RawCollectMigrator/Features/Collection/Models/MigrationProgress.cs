namespace RawCollectMigrator.Features.Collection;

public sealed class MigrationProgress
{
    public int TotalCollections { get; set; }
    public int DoneCollections { get; set; }
    public string CurrentFolder { get; set; } = "";
    public string Phase { get; set; } = "";
}
