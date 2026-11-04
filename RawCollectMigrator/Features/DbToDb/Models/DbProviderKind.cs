namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>마이그레이션 소스 DB 종류. 타겟은 항상 MsSQL(NAIMS2).</summary>
public enum DbProviderKind
{
    MsSql,
    Oracle
}
