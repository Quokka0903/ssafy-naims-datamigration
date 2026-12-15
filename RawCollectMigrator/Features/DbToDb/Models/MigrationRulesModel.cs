using System.Text.Json.Serialization;
using RawCollectMigrator.Features.DbToDb.Models.Rules;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// mapping_rules.json 역직렬화 모델. Python 의 build_mapping / dump_rules_json.py 와
/// 동일한 스키마다. 이 JSON 이 매핑 규칙의 단일 원본(SSOT)이다.
/// </summary>
public sealed class MigrationRulesModel
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("plan")] public List<RulePlanItem> Plan { get; set; } = new();
    [JsonPropertyName("excluded")] public Dictionary<string, string> Excluded { get; set; } = new();
    [JsonPropertyName("referenceOnly")] public Dictionary<string, string> ReferenceOnly { get; set; } = new();
    [JsonPropertyName("dropped")] public Dictionary<string, string> Dropped { get; set; } = new();
    [JsonPropertyName("aliases")] public Dictionary<string, string> Aliases { get; set; } = new();
    [JsonPropertyName("targetOnlyNotes")] public Dictionary<string, string> TargetOnlyNotes { get; set; } = new();
    [JsonPropertyName("manual")] public List<RuleManual> Manual { get; set; } = new();
    [JsonPropertyName("columnRules")] public List<RuleColumn> ColumnRules { get; set; } = new();
    [JsonPropertyName("targetFixedDefault")] public List<RuleFixedDefault> TargetFixedDefault { get; set; } = new();
    [JsonPropertyName("classesFillDefault")] public RuleClassesFill ClassesFillDefault { get; set; } = new();
    [JsonPropertyName("encrypted")] public RuleEncrypted Encrypted { get; set; } = new();
    [JsonPropertyName("gramTypeMap")] public Dictionary<string, int> GramTypeMap { get; set; } = new();
    [JsonPropertyName("refTargetTypeCodes")] public Dictionary<string, int> RefTargetTypeCodes { get; set; } = new();

    // ── 261103 종합묶음 1~7 반영분 ────────────────────────────────

    /// <summary>표별 소스→타겟 컬럼 개명. 전역 aliases 로는 같은 소스명의 표별 분기를 못 적는다.</summary>
    [JsonPropertyName("columnAliasByTable")]
    public Dictionary<string, Dictionary<string, string>> ColumnAliasByTable { get; set; } = new();

    [JsonPropertyName("schemaGeneration")] public RuleSchemaGeneration SchemaGeneration { get; set; } = new();

    /// <summary>
    /// 발췌 단주기 시각 열의 두 꼴(절대 datetime2 · 자정 offset μs). 세대 프로브로는 못 가리므로
    /// 열 실재를 따로 잰다 — <see cref="RuleSsTimeColumns"/> 참조.
    /// </summary>
    [JsonPropertyName("ssTimeColumns")] public RuleSsTimeColumns SsTimeColumns { get; set; } = new();

    /// <summary>NAIMS2 스키마지만 타겟으로 쓰면 안 되는 DB — <see cref="RuleForeignTarget"/> 참조.</summary>
    [JsonPropertyName("foreignTargetDatabases")] public List<RuleForeignTarget> ForeignTargetDatabases { get; set; } = new();

    /// <summary>신규 DB 에서 삭제된 타겟 표 — <see cref="RuleRetiredTarget"/> 참조.</summary>
    [JsonPropertyName("retiredTargetTables")] public List<RuleRetiredTarget> RetiredTargetTables { get; set; } = new();
    [JsonPropertyName("valueTransforms")] public List<RuleValueTransform> ValueTransforms { get; set; } = new();

    /// <summary>규격 enum 열의 값 영역. 세대와 무관하다 — <see cref="RuleEnumDomain"/> 참조.</summary>
    [JsonPropertyName("enumDomains")] public List<RuleEnumDomain> EnumDomains { get; set; } = new();

    /// <summary>0 값 행 사후 점검 범위 — <see cref="RuleZeroRowAudit"/> 참조.</summary>
    [JsonPropertyName("zeroRowAudit")] public RuleZeroRowAudit ZeroRowAudit { get; set; } = new();

    /// <summary>컬럼명 → 세대별 기본값. 소스에 동명 컬럼이 <b>없을 때만</b> 쓴다.</summary>
    [JsonPropertyName("generationDefaults")]
    public Dictionary<string, Dictionary<string, int>> GenerationDefaults { get; set; } = new();

    [JsonPropertyName("supplement")] public RuleSupplement Supplement { get; set; } = new();
    [JsonPropertyName("newTargetColumns")] public List<RuleNewTargetColumn> NewTargetColumns { get; set; } = new();

    /// <summary>COMMENT 계열 컬럼 이관 시 붙일 말머리 (예: "[NAIMS-I]"). 모든 이관 트랙 공통.</summary>
    [JsonPropertyName("commentPrefix")] public string CommentPrefix { get; set; } = "";

    /// <summary>문서·이관에서 제외할 삭제 예정 타겟 컬럼 "table.column".</summary>
    [JsonPropertyName("hiddenTargetColumns")] public List<string> HiddenTargetColumns { get; set; } = new();
}
