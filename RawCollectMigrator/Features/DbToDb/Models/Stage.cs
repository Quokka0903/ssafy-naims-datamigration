namespace RawCollectMigrator.Features.DbToDb;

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
