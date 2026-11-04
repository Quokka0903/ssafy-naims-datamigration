using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>묶음으로 새로 생긴 타겟 컬럼의 처리 (JSON newTargetColumns[]).</summary>
public sealed class RuleNewTargetColumn
{
    public string Target { get; set; } = "";
    public string Column { get; set; } = "";
    /// <summary>"fill" 이면 값을 산출해 채우고, "omit" 이면 INSERT 목록에서 뺀다.</summary>
    public string Action { get; set; } = "omit";
    public string Note { get; set; } = "";

    public string Key => $"{Target}.{Column}";
}
