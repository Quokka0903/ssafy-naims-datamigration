namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>세션 단계.</summary>
public enum Stage
{
    Connect,
    Mapping,
    DryRun,
    Trial,
    Gate,
    Commit,
    Verify,
}
