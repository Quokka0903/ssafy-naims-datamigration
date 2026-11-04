using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>
/// 소스 → 타겟 테이블 이관 계획 한 건 (JSON plan[] 항목).
/// </summary>
public sealed class RulePlanItem
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public string Pk { get; set; } = "";
    public int Level { get; set; }
    public string Category { get; set; } = "";
}
