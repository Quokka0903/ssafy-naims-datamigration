namespace RawCollectMigrator.Features.DbToDb.Models;

public sealed class MigrationReport
{
    public List<TableResult> Tables { get; } = new();
    public bool DryRun { get; init; }
    public int TotalInserted => Tables.Sum(t => t.Inserted);
    /// <summary>부모 행에서 만들어 낸 산출 자식 행(예: 스펙트로그램) 수. <see cref="TotalInserted"/> 에는 들어 있지 않다 — 실제 타겟 증가분은 둘의 합이다.</summary>
    public int TotalDerivedChildren => Tables.Sum(t => t.DerivedChildren);
    public int TotalReused => Tables.Sum(t => t.Reused);
    public int TotalSkipped => Tables.Sum(t => t.Skipped);
    public int TotalErrors => Tables.Sum(t => t.Errors.Count);
}
