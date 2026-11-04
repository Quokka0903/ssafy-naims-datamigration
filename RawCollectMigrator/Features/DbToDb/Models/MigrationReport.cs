namespace RawCollectMigrator.Features.DbToDb.Models;

public sealed class MigrationReport
{
    public List<TableResult> Tables { get; } = new();
    public bool DryRun { get; init; }
    public int TotalInserted => Tables.Sum(t => t.Inserted);
    public int TotalReused => Tables.Sum(t => t.Reused);
    public int TotalSkipped => Tables.Sum(t => t.Skipped);
    public int TotalErrors => Tables.Sum(t => t.Errors.Count);
}
