namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

public sealed class RuleEncrypted
{
    public List<string> Mssql { get; set; } = new();
    public List<string> Oracle { get; set; } = new();
}
