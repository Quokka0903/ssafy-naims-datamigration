namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>고아 레코드에 붙일 부모 후보 하나(콤보 항목). RECORD_ID 0 = 버림.</summary>
public sealed class ParentChoice
{
    public long RecordId { get; init; }          // 0 = 버림
    public string Label { get; init; } = "";
    public override string ToString() => Label;
}
