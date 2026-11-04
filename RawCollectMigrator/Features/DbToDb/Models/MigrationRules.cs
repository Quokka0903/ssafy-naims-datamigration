using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb
{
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

    /// <summary>수동 컬럼 대응 (JSON manual[] 항목). Target 이 null 이면 "대응 없음/미결".</summary>
    public sealed class RuleManual
    {
        public string Source { get; set; } = "";
        public string Column { get; set; } = "";
        public string? Target { get; set; }
        public string Rule { get; set; } = "";
        public string Note { get; set; } = "";
    }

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

    /// <summary>타겟 고정 기본값 (JSON targetFixedDefault[] 항목).</summary>
    public sealed class RuleFixedDefault
    {
        public string Target { get; set; } = "";
        public string Column { get; set; } = "";
        public string Value { get; set; } = "";

        public string Key => $"{Target}.{Column}";
    }

    public sealed class RuleClassesFill
    {
        public string Value { get; set; } = "-1";
        public List<string> Except { get; set; } = new();
        public string Note { get; set; } = "";
    }

    public sealed class RuleEncrypted
    {
        public List<string> Mssql { get; set; } = new();
        public List<string> Oracle { get; set; } = new();
    }

    /// <summary>세대 판정용 프로브 한 건 (JSON schemaGeneration.probes[]).</summary>
    public sealed class RuleGenerationProbe
    {
        public string Id { get; set; } = "";
        public string Table { get; set; } = "";
        public string Column { get; set; } = "";
        /// <summary>어느 261103 종합묶음에서 들어온 열인지 — 섞인 DB 를 되짚을 때 쓴다.</summary>
        public string Bundle { get; set; } = "";
    }

    public sealed class RuleSchemaGeneration
    {
        public List<RuleGenerationProbe> Probes { get; set; } = new();
        /// <summary>프로브가 섞였을 때 행동. "fail" 이면 중단한다.</summary>
        public string OnMixed { get; set; } = "fail";
    }

    /// <summary>
    /// 타겟 컬럼 값 변환 한 건 (JSON valueTransforms[]).
    /// <para>
    /// <b>멱등이 아니다</b> — plus1 을 두 번 걸면 +2 가 된다. 그래서 적용 지점은
    /// 단 한 곳(<c>DbToDbExecutor.TransformMapped</c>)으로 묶어 두고 단위시험으로 보증한다.
    /// </para>
    /// </summary>
    public sealed class RuleValueTransform
    {
        public string Target { get; set; } = "";
        public string Column { get; set; } = "";
        /// <summary>"scale" · "map" · "plus1".</summary>
        public string Kind { get; set; } = "";
        public double Factor { get; set; } = 1.0;
        /// <summary>종전값(문자열) → 최종값.</summary>
        public Dictionary<string, long> Map { get; set; } = new();
        /// <summary>map 에서 나타나면 안 되는 종전값 — 조용히 넘기지 않고 드러낸다.</summary>
        public List<long> Forbid { get; set; } = new();
        /// <summary>map 에 없는 값을 그대로 통과시킬지(E20 MODE 처럼).</summary>
        public bool Passthrough { get; set; }
        public string Note { get; set; } = "";

        public string Key => $"{Target}.{Column}";
    }

    /// <summary>
    /// 규격 enum 한 열의 <b>값 영역</b> (JSON enumDomains[]).
    ///
    /// <para>
    /// <see cref="RuleValueTransform"/> 과 다르다 — 그쪽은 "종전값을 최종값으로 옮기는" 세대 전환이고,
    /// 이쪽은 "이 열에 들어갈 수 있는 값은 이것뿐" 이라는 영역 정의다. 영역은 세대가 아니라 규격에서 온다.
    /// </para>
    /// </summary>
    public sealed class RuleEnumDomain
    {
        public string Target { get; set; } = "";
        public string Column { get; set; } = "";
        /// <summary>규격 E-코드(예: "E22").</summary>
        public string Spec { get; set; } = "";
        /// <summary>이 열에 적법한 값 전부.</summary>
        public List<long> Allowed { get; set; } = new();
        /// <summary>"모른다" 를 뜻하는 적법한 값. 값이 없거나 영역 밖 텍스트일 때 쓴다.</summary>
        public long Unknown { get; set; }
        /// <summary>영역 밖 값 → 적법한 값 (예: 0 → 4). 여기에도 없으면 드러낸다.</summary>
        public Dictionary<string, long> Map { get; set; } = new();
        /// <summary>레거시 텍스트 코드 → 값 (예: "AI" → 1).</summary>
        public Dictionary<string, long> FromText { get; set; } = new();
        public string Note { get; set; } = "";

        public string Key => $"{Target}.{Column}";
    }

    /// <summary>
    /// 0 값 행(결함 표식) 사후 점검 범위 (JSON zeroRowAudit).
    /// <para>열 이름 목록은 NAIMS2 측 D_Check_ZeroRows.sql 을 옮겨 적은 것이다 — 경로로 참조하지 않는다.</para>
    /// </summary>
    public sealed class RuleZeroRowAudit
    {
        /// <summary>enum 으로 보고 0 을 결함으로 세는 열 이름(정수형일 때만).</summary>
        public List<string> Columns { get; set; } = new();
        /// <summary>RawCollectMigrator 가 SQL 을 손으로 쓰는 표.</summary>
        public List<string> HandWrittenTables { get; set; } = new();
        public string Note { get; set; } = "";
    }

    /// <summary>보조정보(로그시트) 적재 규약 (JSON supplement).</summary>
    public sealed class RuleSupplement
    {
        /// <summary>blob 코덱 선택자. 2009 = 로그시트/.alg 원본 바이트.</summary>
        public int DetSonar { get; set; } = 2009;
        /// <summary>해역 이름 → 코드(이미 1기반 — +1 하지 않는다).</summary>
        public Dictionary<string, int> SeaAreaFromName { get; set; } = new();
        public int SeaAreaDefault { get; set; }
    }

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

    /// <summary>
    /// mapping_rules.json 을 로드해 매핑 규칙을 제공하는 단일 접근점.
    ///
    /// Python(docs/schema) 문서 파이프라인과 C# 실행기가 <b>같은 JSON</b> 을 읽는다.
    /// 규칙 수정은 mapping_rules.json 에서 하고, 문서는 파이프라인을, 코드는 재빌드를
    /// 하면 양쪽이 자동으로 일치한다. (2026-07-23 SSOT 통합)
    /// </summary>
    public static class MigrationRules
    {
        private static readonly Lazy<MigrationRulesModel> _model = new(Load);

        public static MigrationRulesModel Model => _model.Value;

        /// <summary>JSON 파일 경로(출력 폴더). 테스트에서 재지정 가능.</summary>
        public static string RulesPath { get; set; } =
            Path.Combine(AppContext.BaseDirectory, "Features", "DbToDb", "mapping_rules.json");

        private static MigrationRulesModel Load()
        {
            var path = ResolvePath();
            if (path == null)
                throw new FileNotFoundException(
                    "mapping_rules.json 을 찾을 수 없습니다. csproj 의 CopyToOutputDirectory 설정을 확인하세요.");

            var json = File.ReadAllText(path);
            var opts = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            };
            return JsonSerializer.Deserialize<MigrationRulesModel>(json, opts)
                   ?? throw new InvalidDataException("mapping_rules.json 파싱 결과가 비어 있습니다.");
        }

        // [NAIMS-ISSUE:MAPPING-RULES-JSON] 단일exe 게시 시 mapping_rules 누락→FileNotFound
        /// <summary>출력 폴더 → 프로젝트 폴더 순으로 JSON 을 찾는다(개발 편의).</summary>
        private static string? ResolvePath()
        {
            if (File.Exists(RulesPath)) return RulesPath;

            // 출력 폴더 바로 아래(플랫 복사)도 확인
            var flat = Path.Combine(AppContext.BaseDirectory, "mapping_rules.json");
            if (File.Exists(flat)) return flat;

            // 개발 중 소스 트리
            var src = Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "Features", "DbToDb", "mapping_rules.json");
            return File.Exists(src) ? Path.GetFullPath(src) : null;
        }

        // ── 편의 접근자 ────────────────────────────────────────────────

        private static Dictionary<string, RuleColumn>? _colRules;
        public static IReadOnlyDictionary<string, RuleColumn> ColumnRules =>
            _colRules ??= Model.ColumnRules.ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, string>? _fixedDefaults;
        public static IReadOnlyDictionary<string, string> FixedDefaults =>
            _fixedDefaults ??= Model.TargetFixedDefault.ToDictionary(
                r => r.Key, r => r.Value, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, string>? _aliases;
        public static IReadOnlyDictionary<string, string> Aliases =>
            _aliases ??= new Dictionary<string, string>(Model.Aliases, StringComparer.OrdinalIgnoreCase);

        // [찾기:dedup감사] 별칭은 소스→타겟 방향이라, 타겟 컬럼명으로 소스명을 되찾으려면 역방향이 필요하다.
        private static Dictionary<string, string>? _reverseAliases;

        /// <summary>
        /// 타겟 컬럼명에 대응하는 소스 컬럼명을 돌려준다(별칭에 없으면 이름이 같다고 본다).
        /// 같은 타겟명으로 가는 소스 별칭이 여럿이면 되돌릴 수 없으므로 그대로 둔다 —
        /// 잘못 되돌리느니 이름이 같다고 두고 호출부가 "소스에 없는 컬럼" 으로 드러내는 편이 낫다.
        /// </summary>
        public static string SourceNameOf(string targetColumn)
        {
            if (_reverseAliases == null)
            {
                var rev = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var dup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (src, tgt) in Aliases)
                {
                    if (!rev.TryAdd(tgt, src)) dup.Add(tgt);
                }
                foreach (var d in dup) rev.Remove(d);
                _reverseAliases = rev;
            }
            return _reverseAliases.TryGetValue(targetColumn, out var s) ? s : targetColumn;
        }

        private static Dictionary<string, string>? _targetOnly;
        public static IReadOnlyDictionary<string, string> TargetOnlyNotes =>
            _targetOnly ??= new Dictionary<string, string>(Model.TargetOnlyNotes, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string>? _dropped;
        public static IReadOnlySet<string> DroppedColumns =>
            _dropped ??= new HashSet<string>(Model.Dropped.Keys, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string>? _excluded;
        public static IReadOnlySet<string> ExcludedTables =>
            _excluded ??= new HashSet<string>(Model.Excluded.Keys, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string>? _refOnly;
        public static IReadOnlySet<string> ReferenceOnlyTables =>
            _refOnly ??= new HashSet<string>(Model.ReferenceOnly.Keys, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string>? _encMs;
        public static IReadOnlySet<string> EncryptedMsSql =>
            _encMs ??= new HashSet<string>(Model.Encrypted.Mssql, StringComparer.OrdinalIgnoreCase);

        private static HashSet<string>? _encOra;
        public static IReadOnlySet<string> EncryptedOracle =>
            _encOra ??= new HashSet<string>(Model.Encrypted.Oracle, StringComparer.OrdinalIgnoreCase);

        /// <summary>레거시 .grm 헤더 cGram 태그 → NAIMS2 GRAM_TYPE 코드.</summary>
        public static int? GramTypeCode(string cGramTag)
        {
            if (string.IsNullOrEmpty(cGramTag)) return null;
            var t = cGramTag.Trim().ToUpperInvariant();
            // "V1".."V4" 는 두 글자, 그 외(L/D)는 첫 글자로 판정
            if (Model.GramTypeMap.TryGetValue(t, out var v)) return v;
            var head = t.Substring(0, 1);
            return Model.GramTypeMap.TryGetValue(head, out var v2) ? v2 : (int?)null;
        }

        /// <summary>REF_TARGET_TYPE 코드 (VESSEL=5 등).</summary>
        public static int RefTargetType(string name) =>
            Model.RefTargetTypeCodes.TryGetValue(name.ToUpperInvariant(), out var v) ? v : -1;

        public static RuleColumn? ColumnRule(string targetTable, string targetColumn) =>
            ColumnRules.TryGetValue($"{targetTable}.{targetColumn}", out var r) ? r : null;

        public static string? FixedDefault(string targetTable, string targetColumn) =>
            FixedDefaults.TryGetValue($"{targetTable}.{targetColumn}", out var v) ? v : null;

        // ── 261103 묶음 반영분 접근자 ─────────────────────────────────

        private static Dictionary<string, RuleValueTransform>? _transforms;
        public static IReadOnlyDictionary<string, RuleValueTransform> ValueTransforms =>
            _transforms ??= Model.ValueTransforms
                .GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        public static RuleValueTransform? ValueTransform(string targetTable, string targetColumn) =>
            ValueTransforms.TryGetValue($"{targetTable}.{targetColumn}", out var t) ? t : null;

        private static Dictionary<string, RuleEnumDomain>? _enumDomains;
        public static IReadOnlyDictionary<string, RuleEnumDomain> EnumDomains =>
            _enumDomains ??= Model.EnumDomains
                .GroupBy(d => d.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        public static RuleEnumDomain? EnumDomain(string targetTable, string targetColumn) =>
            EnumDomains.TryGetValue($"{targetTable}.{targetColumn}", out var d) ? d : null;

        private static Dictionary<string, RuleNewTargetColumn>? _newCols;
        public static IReadOnlyDictionary<string, RuleNewTargetColumn> NewTargetColumns =>
            _newCols ??= Model.NewTargetColumns
                .GroupBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        /// <summary>묶음 신규 컬럼 중 INSERT 목록에서 빼야 하는 것인지.</summary>
        public static bool IsOmittedNewColumn(string targetTable, string targetColumn) =>
            NewTargetColumns.TryGetValue($"{targetTable}.{targetColumn}", out var c)
            && c.Action.Equals("omit", StringComparison.OrdinalIgnoreCase);

        /// <summary>표별 개명을 적용해 소스 컬럼명에 대응하는 타겟 컬럼명을 돌려준다(없으면 null).</summary>
        public static string? RenamedTarget(string? targetTable, string sourceColumn)
        {
            if (string.IsNullOrEmpty(targetTable)) return null;
            foreach (var (tbl, map) in Model.ColumnAliasByTable)
            {
                if (!tbl.Equals(targetTable, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var (src, tgt) in map)
                    if (src.Equals(sourceColumn, StringComparison.OrdinalIgnoreCase)) return tgt;
            }
            return null;
        }

        public static bool IsClassesFillColumn(string targetColumn) =>
            !Model.ClassesFillDefault.Except.Contains(targetColumn, StringComparer.OrdinalIgnoreCase);

        /// <summary>COMMENT 계열 컬럼 이관 시 붙일 말머리(예: "[NAIMS-I]").</summary>
        public static string CommentPrefix => Model.CommentPrefix;

        private static HashSet<string>? _hidden;
        public static IReadOnlySet<string> HiddenTargetColumns =>
            _hidden ??= new HashSet<string>(Model.HiddenTargetColumns, StringComparer.OrdinalIgnoreCase);

        public static bool IsHidden(string targetTable, string targetColumn) =>
            HiddenTargetColumns.Contains($"{targetTable}.{targetColumn}");

        /// <summary>대상 컬럼이 COMMENT 계열(말머리 대상)인지. REF_COMMENT 는 고정값이라 제외.</summary>
        public static bool IsCommentColumn(string targetColumn) =>
            targetColumn.EndsWith("COMMENT", StringComparison.OrdinalIgnoreCase)
            && !targetColumn.Equals("REF_COMMENT", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 레거시 COMMENT 값에 말머리를 붙인다. 모든 이관 트랙(DB→DB / 원음 / 발췌)이 공통으로 호출한다.
        /// 빈 값·이미 말머리가 있는 값은 그대로 둔다.
        /// </summary>
        public static string? ApplyCommentPrefix(string? legacyComment)
        {
            var pfx = CommentPrefix;
            if (string.IsNullOrEmpty(pfx)) return legacyComment;
            var v = legacyComment ?? "";
            if (v.StartsWith(pfx, StringComparison.Ordinal)) return v;   // 중복 방지
            return string.IsNullOrWhiteSpace(v) ? pfx : pfx + " " + v;
        }
    }
}
