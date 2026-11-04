using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>타겟 컬럼별 산출/변환 규칙 (JSON columnRules[] 항목).</summary>
public sealed class RuleColumn
{
    public string Target { get; set; } = "";
    public string Column { get; set; } = "";
    public string Rule { get; set; } = "";
    public string Verdict { get; set; } = "";
    public string Note { get; set; } = "";

    public string Key => $"{Target}.{Column}";
}
