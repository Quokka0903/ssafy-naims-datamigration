namespace RawCollectMigrator.Features.DbToDb.Models;

public sealed class ColumnInfo
{
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";
    public int? MaxLength { get; init; }
    public string Nullable { get; init; } = "";
    public int Ordinal { get; init; }

    public string TypeText => MaxLength.HasValue && MaxLength.Value > 0
        ? $"{DataType}({MaxLength})"
        : DataType;
}
