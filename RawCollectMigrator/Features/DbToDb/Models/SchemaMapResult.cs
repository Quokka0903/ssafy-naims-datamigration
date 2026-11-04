namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>사전 매핑 리스트 산출 결과.</summary>
public sealed class SchemaMapResult
{
    public List<SchemaMapTable> Tables { get; } = new();
    public List<SchemaMapRow> Rows { get; } = new();
    /// <summary>전체 수준 문제(게이트 G2 판정 근거).</summary>
    public List<string> Problems { get; } = new();

    public int TotalRows => Rows.Count;
    public int Unmapped => Rows.Count(r => r.Status == "소스에만");
    public int Pending => Rows.Count(r =>
        r.Verdict.Contains("미결") || r.Verdict.Contains("확인"));
    public int UndecidedTargets => Tables.Count(t => t.TargetTable.StartsWith('('));
}
