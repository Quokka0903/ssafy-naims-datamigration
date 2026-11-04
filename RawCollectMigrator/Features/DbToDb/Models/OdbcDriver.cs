using RawCollectMigrator.Features.DbToDb.Services;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>설치된 ODBC 드라이버 한 건.</summary>
public sealed record OdbcDriver(string Name, string Bitness)
{
    public bool UsableHere => Bitness == OdbcCatalog.Bitness;
    public DbProviderKind? GuessKind => OdbcCatalog.GuessKindFromDriver(Name);
    public string Display => $"{Name}   [{Bitness}{(UsableHere ? "" : " ✗사용불가")}]";
}
