namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>암호화된 컬럼 한 건.</summary>
public sealed record EncryptedColumn(string Table, string Column, int TargetMaxLength, bool Required)
{
    public string Key => $"{Table}.{Column}";
}
