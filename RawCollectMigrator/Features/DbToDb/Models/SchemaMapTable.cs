namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>사전 매핑 리스트의 테이블 단위 요약.</summary>
public sealed class SchemaMapTable
{
    public string SourceTable { get; init; } = "";
    public string TargetTable { get; init; } = "";
    public string Category { get; init; } = "";
    public int Level { get; init; }
    public long? SourceRows { get; set; }
    public long? TargetRows { get; set; }
    public int Exact { get; set; }
    public int Renamed { get; set; }
    public int SourceOnly { get; set; }
    public int TargetOnly { get; set; }
    /// <summary>이 테이블에서 발견된 문제(타겟 미확정, 소스 컬럼 부재 등).</summary>
    public List<string> Problems { get; } = new();
}
