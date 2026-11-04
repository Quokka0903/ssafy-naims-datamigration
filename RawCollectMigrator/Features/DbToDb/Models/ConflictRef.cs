namespace RawCollectMigrator.Features.DbToDb.Models;

// [찾기:충돌해결]
/// <summary>멱등 충돌 한 건. 어느 행이, 어느 컬럼이, 무엇에서 무엇으로 달라지는지.</summary>
public sealed class ConflictRef
{
    public string SourceTable { get; init; } = "";
    public string TargetTable { get; init; } = "";
    public long SourcePk { get; init; }
    public long TargetRecordId { get; init; }
    /// <summary>다른 컬럼들: (타겟 컬럼, 지금 타겟 값, 소스에서 오는 값).</summary>
    public List<(string Column, string TargetValue, string SourceValue)> Diffs { get; } = new();
}
