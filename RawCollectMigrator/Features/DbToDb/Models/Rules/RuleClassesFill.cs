namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

public sealed class RuleClassesFill
{
    public string Value { get; set; } = "-1";
    public List<string> Except { get; set; } = new();
    public string Note { get; set; } = "";
}
