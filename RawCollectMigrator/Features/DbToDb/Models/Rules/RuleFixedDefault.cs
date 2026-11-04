namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

/// <summary>타겟 고정 기본값 (JSON targetFixedDefault[] 항목).</summary>
public sealed class RuleFixedDefault
{
    public string Target { get; set; } = "";
    public string Column { get; set; } = "";
    public string Value { get; set; } = "";

    public string Key => $"{Target}.{Column}";
}
