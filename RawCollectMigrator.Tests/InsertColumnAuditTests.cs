using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 손으로 쓴 INSERT 문의 열 목록을 타겟 스키마 덤프와 대조한다 (DB 불필요) — docs/13 M3.
///
/// <para>
/// 왜 필요한가. 2026-11-03 enum DEFAULT 0 규칙 이후 INSERT 에서 <b>빠진</b> enum 열은 DEFAULT 0,
/// 곧 결함 행이 된다. 그리고 DB 에 CHECK 가 거의 없어(12번 G2) <b>리터럴로 박은</b> 틀린 값도 그대로 들어간다.
/// 둘 다 적재는 성공하고 화면에서만 틀린다. 그래서 소스의 SQL 을 직접 읽어 본다.
/// </para>
///
/// <para>
/// 기준 스키마는 저장소의 <c>docs/schema/naims2_schema.json</c>(개발 DB 덤프, 열마다 DEFAULT 포함)이다.
/// 덤프 갱신은 <c>dump_naims2.ps1 -Json</c>, 드리프트 감시는 <c>check_schema_drift.ps1</c> 의 몫이다.
/// </para>
/// </summary>
public sealed class InsertColumnAuditTests
{
    // ── 위치 ──────────────────────────────────────────────────────

    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "..", "..", "..", ".."));

    /// <summary>
    /// 손으로 쓴 INSERT 가 사는 폴더. 파일이 아니라 폴더로 지정한다 — 파일을 나눠도 문장을 놓치지 않게.
    /// (DB→DB 트랙의 INSERT 는 컬럼 목록을 실행 시 조립하므로 이 감사의 대상이 아니다.)
    /// </summary>
    private static readonly string[] SourceDirs =
    {
        Path.Combine("RawCollectMigrator", "Features", "ExtractRaw", "Services"),
        Path.Combine("RawCollectMigrator", "Features", "Collection", "Services"),
    };

    static InsertColumnAuditTests()
    {
        if (!File.Exists(MigrationRules.RulesPath))
        {
            var src = Path.Combine(RepoRoot, "RawCollectMigrator", "Features", "DbToDb", "mapping_rules.json");
            if (File.Exists(src)) MigrationRules.RulesPath = src;
        }
    }

    /// <summary>
    /// SQL 안의 보간 구멍 → 그 자리에 들어갈 열을 정하는 (표, 소스 열). 세대마다 이름이 다르다.
    /// 여기 없는 구멍이 나오면 시험이 실패한다 — 모르는 보간을 통과시키지 않는다.
    /// </summary>
    private static readonly Dictionary<string, Func<TargetProfile, string, string>> Holes = new()
    {
        // 묶음 5 A: PROCESSING_STATE → OPERATION_STATE (세대 개명)
        ["stateCol"] = (p, _) => p.ResolveColumn("PREC_SRC_SIG", "PROCESSING_STATE"),

        // [찾기:시각열] 2026-11-05 삭제 전/후로 이름과 단위가 갈린다. 세대 개명이 아니라
        //   <b>열 실재</b>로 정해지므로(묶음 프로브가 이 삭제를 보지 않는다) 전용 판정을 쓴다.
        //   구멍이 쓰인 표에 따라 달라지므로 문장의 표 이름을 받아 푼다.
        ["ssStartCol"] = (p, table) => p.SsTimeColumn(table, start: true),
        ["ssEndCol"] = (p, table) => p.SsTimeColumn(table, start: false),
    };

    // ── 모델 ──────────────────────────────────────────────────────

    public sealed record InsertStmt(string File, int Line, string Table,
                                    IReadOnlyList<string> Columns, IReadOnlyList<string> Values);

    public sealed record SchemaCol(string Table, string Column, string Type, bool Nullable,
                                   bool Identity, bool Computed, string? Default);

    // ── 1) 실제 소스 ──────────────────────────────────────────────

    [Fact]
    public void Real_insert_statements_have_no_violations()
    {
        var stmts = LoadRealStatements();
        var schema = LoadSchema();
        var violations = Audit(stmts, schema, TargetProfile.ForGeneration(SchemaGeneration.Final1));

        Assert.True(violations.Count == 0,
            "손으로 쓴 INSERT 에 문제가 있습니다:\n  " + string.Join("\n  ", violations));
    }

    // [찾기:시각열]
    /// <summary>
    /// 같은 INSERT 문이 <b>구세대 타겟에서도</b> 성립해야 한다 — 시각 열이 아직 자정 offset μs 인 DB.
    ///
    /// <para>왜 따로 보나: 저장소 덤프는 신세대 하나뿐이라 위 시험은 신세대 이름만 본다.
    /// 2026-11-30 에 실제로 신세대 이름(<c>START_DATETIME</c>)을 박아 구세대 타겟의 발췌 트랙을
    /// 깨뜨렸고, 신세대 덤프로는 그것이 보이지 않았다. 그래서 덤프를 <b>삭제 전 상태로 되돌려</b>
    /// 같은 문장을 다시 감사한다.</para>
    ///
    /// <para>겨냥하는 상태는 <b>묶음 1~7 은 적용됐고 시각 열 삭제만 안 된</b> DB 다 —
    /// 세대 프로브가 이 삭제를 보지 않으므로 실재할 수 있는 조합이고, 현장이 그럴 수 있다.
    /// (묶음 자체가 미적용인 완전 구세대는 이 시험의 범위가 아니다 — 거리·ENUM 개명까지 되돌려야 한다.)</para>
    /// </summary>
    [Fact]
    public void Real_insert_statements_also_fit_pre_drop_schema()
    {
        var oldSchema = LoadSchema().Select(c =>
            SsTimeTables.Contains(c.Table) && PreDropRename.TryGetValue(c.Column, out var legacy)
                ? c with { Column = legacy, Type = "bigint" }
                : c).ToList();

        var profile = TargetProfile.ForGeneration(
            SchemaGeneration.Final1, SsTimeColumnKind.DayOffsetMicros);

        var violations = Audit(LoadRealStatements(), oldSchema, profile);

        Assert.True(violations.Count == 0,
            "구세대(삭제 전) 타겟에서 깨지는 INSERT 가 있습니다:\n  " + string.Join("\n  ", violations));
    }

    private static readonly HashSet<string> SsTimeTables =
        new(StringComparer.OrdinalIgnoreCase) { "PREC_SRC_SS_SIG_EVENT", "PREC_SRC_SS_SIG_SEGMENT" };

    /// <summary>삭제 전 이름(2026-11-05 이전). 자정 offset μs 라 타입도 bigint 였다.</summary>
    private static readonly Dictionary<string, string> PreDropRename =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["START_DATETIME"] = "START_MICROSEC",
            ["END_DATETIME"] = "END_MICROSEC",
        };

    /// <summary>
    /// 소스가 실제로 쓰는 표와 SSOT 의 점검 범위(zeroRowAudit.handWrittenTables)가 같아야 한다.
    /// 새 INSERT 가 생겼는데 사후 점검(check_zero_rows.ps1)이 그 표를 안 보면 그물에 구멍이 난다.
    /// </summary>
    [Fact]
    public void Parsed_tables_match_ssot_hand_written_tables()
    {
        var parsed = LoadRealStatements().Select(s => s.Table).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ssot = MigrationRules.Model.ZeroRowAudit.HandWrittenTables.ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.True(parsed.SetEquals(ssot),
            $"소스 INSERT 표 [{string.Join(", ", parsed.OrderBy(x => x))}] 와 " +
            $"zeroRowAudit.handWrittenTables [{string.Join(", ", ssot.OrderBy(x => x))}] 가 다릅니다.");
    }

    /// <summary>파서가 아무것도 못 읽고 통과하는 일을 막는다.</summary>
    [Fact]
    public void Parser_reads_every_known_insert()
    {
        var stmts = LoadRealStatements();
        // 발췌 7문(사전점검 1 + 실적재 6) · 원음 4문(사전점검 1 + 실적재 3) — 2026-11-04 실독
        Assert.Equal(11, stmts.Count);
        Assert.All(stmts, s => Assert.Equal(s.Columns.Count, s.Values.Count));
    }

    // ── 2) 점검기가 실제로 잡는지 (공허한 통과 방지) ─────────────

    /// <summary>1차 반영이 놓친 바로 그 문장 — PREC_SRC_NB_SIG 에 DELETED 리터럴 0.</summary>
    [Fact]
    public void Audit_catches_literal_in_ruled_column_like_old_nb_sig()
    {
        const string Old = @"
INSERT INTO PREC_SRC_NB_SIG
( REF_PREC_SRC_SIG_ID, REF_EXTRACT_DATA_STORE_ID,
  EXTRACT_START_DATETIME, EXTRACT_END_DATETIME,
  LOFAR_START_FREQ, LOFAR_END_FREQ, DEMON_START_FREQ, DEMON_END_FREQ,
  IS_TRAINING, CHNG_DATETIME, DELETED )
VALUES ( @sig, @store, @st, @ed, 0, @nyq, 0, @nyq, 0, @chngDt, 0 );";

        var v = Audit(Parse("synthetic", Old), LoadSchema(), TargetProfile.ForGeneration(SchemaGeneration.Final1));
        var hit = Assert.Single(v);
        Assert.Contains("PREC_SRC_NB_SIG.DELETED", hit);
        Assert.Contains("리터럴", hit);
    }

    [Fact]
    public void Audit_catches_literal_zero_in_enum_column_without_rule()
    {
        // DETECT_TYPE 는 enumDomains 규칙이 있고, MODE 는 valueTransforms 규칙이 있다 → 둘 다 리터럴 금지
        const string Bad = @"
INSERT INTO PREC_SRC_SS_SIG_SEGMENT
( REF_PREC_SRC_SS_SIG_EVENT_ID, SEGMENT_LENGTH_MICROSEC, LDA_X, LDA_Y, DETECT_TYPE, FRAME_COUNT,
  START_FREQ, END_FREQ, MODE, CENTER_FREQ, BANDWIDTH, IS_TRAINING )
VALUES ( @ev, @len, @x, @y, 0, @fc, @sf, @ef, 0, @cf, @bw, 0 );";

        var v = Audit(Parse("synthetic", Bad), LoadSchema(), TargetProfile.ForGeneration(SchemaGeneration.Final1));
        Assert.Contains(v, x => x.Contains("PREC_SRC_SS_SIG_SEGMENT.DETECT_TYPE"));
        Assert.Contains(v, x => x.Contains("PREC_SRC_SS_SIG_SEGMENT.MODE"));
        Assert.DoesNotContain(v, x => x.Contains(".IS_TRAINING"));   // 0 = 원본, 명시값이다
    }

    [Fact]
    public void Audit_catches_missing_not_null_column()
    {
        // DETECT_TYPE(NOT NULL, DEFAULT 없음)를 뺐다 → 실행 시점에 INSERT 가 실패한다
        const string Bad = @"
INSERT INTO PREC_SRC_SS_SIG_SEGMENT
( REF_PREC_SRC_SS_SIG_EVENT_ID, SEGMENT_LENGTH_MICROSEC, LDA_X, LDA_Y, FRAME_COUNT,
  START_FREQ, END_FREQ, MODE, CENTER_FREQ, BANDWIDTH, IS_TRAINING )
VALUES ( @ev, @len, @x, @y, @fc, @sf, @ef, @mode, @cf, @bw, @isTraining );";

        var v = Audit(Parse("synthetic", Bad), LoadSchema(), TargetProfile.ForGeneration(SchemaGeneration.Final1));
        Assert.Contains(v, x => x.Contains("PREC_SRC_SS_SIG_SEGMENT.DETECT_TYPE") && x.Contains("NOT NULL"));
    }

    [Fact]
    public void Audit_catches_omitted_enum_column_that_has_a_default()
    {
        // 덤프를 고쳐 MODE 에 DEFAULT 0 이 붙었다고 가정한다(규칙 S1 이 그 열에 닿은 상황).
        var schema = LoadSchema()
            .Select(c => c.Table == "PREC_SRC_SS_SIG_SEGMENT" && c.Column == "MODE"
                         ? c with { Default = "((0))" } : c)
            .ToList();
        const string Bad = @"
INSERT INTO PREC_SRC_SS_SIG_SEGMENT
( REF_PREC_SRC_SS_SIG_EVENT_ID, SEGMENT_LENGTH_MICROSEC, LDA_X, LDA_Y, DETECT_TYPE, FRAME_COUNT,
  START_FREQ, END_FREQ, CENTER_FREQ, BANDWIDTH, IS_TRAINING )
VALUES ( @ev, @len, @x, @y, @dt, @fc, @sf, @ef, @cf, @bw, @isTraining );";

        var v = Audit(Parse("synthetic", Bad), schema, TargetProfile.ForGeneration(SchemaGeneration.Final1));
        Assert.Contains(v, x => x.Contains("PREC_SRC_SS_SIG_SEGMENT.MODE") && x.Contains("DEFAULT"));
    }

    [Fact]
    public void Audit_catches_renamed_column_like_g1()
    {
        // 12번 G1: 신세대에는 PROCESSING_STATE 가 없다(OPERATION_STATE 로 개명)
        const string Bad = @"INSERT INTO PREC_SRC_SIG (REF_EXT_SIG_ID, PROCESSING_STATE) VALUES (@a, @b);";
        var v = Audit(Parse("synthetic", Bad), LoadSchema(), TargetProfile.ForGeneration(SchemaGeneration.Final1));
        Assert.Contains(v, x => x.Contains("PREC_SRC_SIG.PROCESSING_STATE") && x.Contains("없는 열"));
    }

    [Fact]
    public void Audit_rejects_unknown_interpolation_hole()
    {
        const string Bad = @"INSERT INTO PREC_SRC_SIG (REF_EXT_SIG_ID, {mystery}) VALUES (@a, @b);";
        var v = Audit(Parse("synthetic", Bad), LoadSchema(), TargetProfile.ForGeneration(SchemaGeneration.Final1));
        Assert.Contains(v, x => x.Contains("{mystery}"));
    }

    // ── 점검기 ────────────────────────────────────────────────────

    private static readonly Regex NumericLiteral = new(@"^-?\d+(\.\d+)?$", RegexOptions.Compiled);
    private static readonly HashSet<string> IntTypes = new(StringComparer.OrdinalIgnoreCase) { "int", "smallint", "tinyint" };

    /// <summary>
    /// 네 가지를 본다.
    /// (A) 열이 타겟에 실재하나 — 12번 G1(개명) 같은 하드 실패를 DB 없이 미리 잡는다.
    /// (B) DEFAULT 가 붙은 enum 열을 빠뜨리지 않았나 — S1 이후 그 DEFAULT 는 0, 곧 결함 행이다.
    /// (C) 규칙이 있는 열에 리터럴을 박지 않았나 — 세대마다 정상값이 달라 리터럴은 어느 한쪽에서 틀린다.
    ///     규칙이 없는 enum 열(zeroRowAudit.columns)에는 리터럴 0 만 금한다.
    /// (D) NOT NULL · DEFAULT 없음 열을 빠뜨리지 않았나 — 실행 시점 INSERT 실패를 미리 잡는다.
    /// </summary>
    public static List<string> Audit(IEnumerable<InsertStmt> stmts, IReadOnlyList<SchemaCol> schema, TargetProfile profile)
    {
        var byTable = schema.GroupBy(c => c.Table, StringComparer.OrdinalIgnoreCase)
                            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var enumNames = MigrationRules.Model.ZeroRowAudit.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bad = new List<string>();

        foreach (var st in stmts)
        {
            string at = $"{st.File}:{st.Line}";
            if (!byTable.TryGetValue(st.Table, out var tcols))
            {
                bad.Add($"{at} {st.Table}: 타겟 스키마에 없는 표입니다.");
                continue;
            }
            if (st.Columns.Count != st.Values.Count)
            {
                bad.Add($"{at} {st.Table}: 열 {st.Columns.Count}개 · 값 {st.Values.Count}개 — 개수가 다릅니다.");
                continue;
            }

            var colIndex = tcols.ToDictionary(c => c.Column, StringComparer.OrdinalIgnoreCase);
            var listed = AuditListedColumns(st, at, colIndex, enumNames, profile, bad);
            AuditOmittedColumns(st, at, tcols, listed, enumNames, bad);
        }
        return bad;
    }

    /// <summary>(A) 열 존재 · (C) 규칙 열 리터럴 · enum 리터럴 0. 실제로 적힌 열 이름을 돌려준다(보간 해석 후).</summary>
    private static HashSet<string> AuditListedColumns(
        InsertStmt st, string at, Dictionary<string, SchemaCol> colIndex, HashSet<string> enumNames,
        TargetProfile profile, List<string> bad)
    {
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < st.Columns.Count; i++)
        {
            string name = st.Columns[i];
            var hole = Regex.Match(name, @"^\{(\w+)\}$");
            if (hole.Success)
            {
                if (!Holes.TryGetValue(hole.Groups[1].Value, out var resolve))
                {
                    bad.Add($"{at} {st.Table}: 모르는 보간 {name} — InsertColumnAuditTests.Holes 에 등록하세요.");
                    continue;
                }
                name = resolve(profile, st.Table);
            }
            listed.Add(name);

            // (A)
            if (!colIndex.TryGetValue(name, out var col))
            {
                bad.Add($"{at} {st.Table}.{name}: 타겟에 없는 열입니다(개명·삭제 확인).");
                continue;
            }

            // (C)
            string val = st.Values[i];
            bool isLiteral = NumericLiteral.IsMatch(val) || (val.StartsWith('\'') && val.EndsWith('\''));
            bool hasRule = MigrationRules.ValueTransform(st.Table, name) != null
                           || MigrationRules.EnumDomain(st.Table, name) != null;
            if (isLiteral && hasRule)
                bad.Add($"{at} {st.Table}.{name}: 규칙이 있는 열에 리터럴 {val} — 세대·규격 값은 TargetProfile 을 거쳐야 합니다.");
            else if (val == "0" && enumNames.Contains(name) && IntTypes.Contains(col.Type))
                bad.Add($"{at} {st.Table}.{name}: enum 열에 리터럴 0 — S1 이후 0 은 결함 표식입니다.");
        }
        return listed;
    }

    /// <summary>(B) DEFAULT 있는 enum 열 누락 · (D) NOT NULL · DEFAULT 없음 열 누락.</summary>
    private static void AuditOmittedColumns(
        InsertStmt st, string at, List<SchemaCol> tcols, HashSet<string> listed, HashSet<string> enumNames,
        List<string> bad)
    {
        foreach (var c in tcols)
        {
            if (c.Identity || c.Computed || listed.Contains(c.Column)) continue;

            // (B)
            if (c.Default != null && enumNames.Contains(c.Column) && IntTypes.Contains(c.Type))
                bad.Add($"{at} {st.Table}.{c.Column}: DEFAULT {c.Default} 인 enum 열이 INSERT 에서 빠졌습니다 — " +
                        "값을 명시하지 않으면 그 DEFAULT 가 들어갑니다(S1 이후 0 = 결함).");
            // (D)
            else if (!c.Nullable && c.Default == null)
                bad.Add($"{at} {st.Table}.{c.Column}: NOT NULL · DEFAULT 없음인데 INSERT 에서 빠졌습니다 — 실행 시 실패합니다.");
        }
    }


    // ── 읽기 ──────────────────────────────────────────────────────

    private static List<InsertStmt> LoadRealStatements()
    {
        var all = new List<InsertStmt>();
        foreach (var rel in SourceDirs)
        {
            var dir = Path.Combine(RepoRoot, rel);
            Assert.True(Directory.Exists(dir), $"소스 폴더가 없습니다: {dir}");
            foreach (var path in Directory.GetFiles(dir, "*.cs").OrderBy(f => f, StringComparer.Ordinal))
                all.AddRange(Parse(Path.GetFileName(path), File.ReadAllText(path)));
        }
        return all;
    }

    private static List<SchemaCol> LoadSchema()
    {
        var path = Path.Combine(RepoRoot, "docs", "schema", "naims2_schema.json");
        Assert.True(File.Exists(path), $"스키마 덤프가 없습니다: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var list = new List<SchemaCol>();
        foreach (var e in doc.RootElement.GetProperty("columns").EnumerateArray())
        {
            string? dflt = e.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.String
                           ? d.GetString() : null;
            list.Add(new SchemaCol(
                e.GetProperty("table").GetString()!, e.GetProperty("column").GetString()!,
                e.GetProperty("type").GetString()!, e.GetProperty("nullable").GetBoolean(),
                e.GetProperty("identity").GetBoolean(), e.GetProperty("computed").GetBoolean(), dflt));
        }
        // 열마다 default 키가 있어야 (B) 가 뜻을 갖는다 — 옛 덤프면 여기서 드러낸다.
        Assert.True(doc.RootElement.GetProperty("columns").EnumerateArray()
                       .All(e => e.TryGetProperty("default", out _)),
            "naims2_schema.json 에 default 가 없습니다 — dump_naims2.ps1 -Json 으로 다시 뜨세요.");
        return list;
    }

    private static readonly Regex InsertHead =
        new(@"INSERT\s+INTO\s+([A-Z][A-Z0-9_]*)\s*\(", RegexOptions.Compiled);

    /// <summary>
    /// C# 소스에서 INSERT 문을 꺼낸다. 문자열 이어붙이기(<c>"…" + $"…"</c>)를 먼저 걷어
    /// 한 덩어리 SQL 로 만든 뒤, 괄호 균형으로 열 목록과 VALUES 목록을 자른다.
    /// </summary>
    public static List<InsertStmt> Parse(string file, string src)
    {
        var joined = Regex.Replace(src, "\"\\s*\\+\\s*\\$?@?\"", "");
        var result = new List<InsertStmt>();

        foreach (Match m in InsertHead.Matches(joined))
        {
            int lineStart = joined.LastIndexOf('\n', m.Index) + 1;
            if (joined.AsSpan(lineStart, m.Index - lineStart).TrimStart().StartsWith("//")) continue;

            int open = m.Index + m.Length - 1;
            var cols = SplitTop(Balanced(joined, open, out int afterCols));
            int v = joined.IndexOf("VALUES", afterCols, StringComparison.Ordinal);
            if (v < 0) continue;
            var vals = SplitTop(Balanced(joined, joined.IndexOf('(', v), out _));

            int line = joined.Take(m.Index).Count(ch => ch == '\n') + 1;
            result.Add(new InsertStmt(file, line, m.Groups[1].Value, cols, vals));
        }
        return result;
    }

    private static string Balanced(string s, int open, out int after)
    {
        int depth = 0;
        for (int i = open; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && --depth == 0) { after = i + 1; return s.Substring(open + 1, i - open - 1); }
        }
        throw new InvalidDataException("괄호가 닫히지 않았습니다.");
    }

    private static List<string> SplitTop(string s)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        bool inStr = false;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '\'') inStr = !inStr;
            else if (inStr) continue;
            else if (ch == '(') depth++;
            else if (ch == ')') depth--;
            else if (ch == ',' && depth == 0) { parts.Add(s[start..i].Trim()); start = i + 1; }
        }
        parts.Add(s[start..].Trim());
        return parts;
    }
}
