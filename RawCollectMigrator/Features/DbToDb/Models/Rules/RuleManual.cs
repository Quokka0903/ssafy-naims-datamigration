using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>수동 컬럼 대응 (JSON manual[] 항목). Target 이 null 이면 "대응 없음/미결".</summary>
public sealed class RuleManual
{
    public string Source { get; set; } = "";
    public string Column { get; set; } = "";
    public string? Target { get; set; }
    public string Rule { get; set; } = "";
    public string Note { get; set; } = "";
}
