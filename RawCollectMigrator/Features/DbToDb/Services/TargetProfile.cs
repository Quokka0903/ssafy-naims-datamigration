using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Models.Rules;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 타겟 DB 의 세대를 실측해 두고, 세대에 따라 달라지는 값을 한 곳에서 돌려준다.
///
/// <para>
/// 왜 계층을 따로 두나 — 261103 종합묶음 1~7 이 들어오면서 같은 컬럼의 뜻이 달라졌다
/// (DELETED 0/1 → 1/2, 거리 km → m, PROCESSING_STATE 0-based → 1-based).
/// 세 환경이 서로 다른 세대에 있으므로, 어느 한쪽을 코드에 박으면 다른 환경에서 조용히 틀린다.
/// 그래서 <see cref="ProbeAsync"/> 로 <b>이관 직전에</b> 재고, 값 변환은 전부 여기를 거친다.
/// </para>
///
/// <para>
/// <b>주의 — <see cref="Transform"/> 은 멱등이 아니다.</b> plus1 을 두 번 걸면 +2 가 된다.
/// 호출 지점은 <c>DbToDbExecutor.TransformMapped</c> 한 곳으로 유지하고,
/// 단위시험(<c>TargetProfileTests</c>)이 그 단일성을 지킨다.
/// </para>
/// </summary>
public sealed class TargetProfile
{
    private readonly List<GenerationProbeResult> _probes = new();

    /// <summary>표 → 시각 열 꼴. 프로브로 잰 결과(<see cref="SsTimeColumnsFor"/>).</summary>
    private readonly Dictionary<string, SsTimeColumnKind> _ssTime =
        new(StringComparer.OrdinalIgnoreCase);

    private TargetProfile(SchemaGeneration generation, IEnumerable<GenerationProbeResult> probes,
                          IEnumerable<KeyValuePair<string, SsTimeColumnKind>>? ssTime = null)
    {
        Generation = generation;
        _probes.AddRange(probes);
        if (ssTime == null) return;
        foreach (var (table, kind) in ssTime) _ssTime[table] = kind;
    }

    public SchemaGeneration Generation { get; }

    public IReadOnlyList<GenerationProbeResult> Probes => _probes;

    /// <summary>
    /// 프로브를 돌리지 않고 세대를 지정한다(단위시험·오프라인 전용).
    /// </summary>
    /// <param name="generation">가정할 세대.</param>
    /// <param name="ssTime">
    /// 시각 열 꼴([찾기:시각열]). 주지 않으면 세대에서 추정한다 — Final1 → 절대 · Legacy0 → 자정 offset μs.
    /// <b>추정일 뿐이다</b>: 실제 삭제 여부는 세대와 독립이므로(묶음 프로브가 보지 않는다)
    /// 실행 경로는 반드시 <see cref="ProbeAsync"/> 로 재서 쓴다.
    /// </param>
    public static TargetProfile ForGeneration(SchemaGeneration generation, SsTimeColumnKind? ssTime = null)
    {
        var kind = ssTime ?? (generation == SchemaGeneration.Final1
            ? SsTimeColumnKind.Absolute
            : SsTimeColumnKind.DayOffsetMicros);
        var spec = MigrationRules.Model.SsTimeColumns;
        var map = spec.Tables.Select(t => new KeyValuePair<string, SsTimeColumnKind>(t, kind));
        return new TargetProfile(generation, Array.Empty<GenerationProbeResult>(), map);
    }

    // ── 시각 열 꼴 ────────────────────────────────────────────────

    /// <summary>
    /// 이 표의 시각 열 꼴 — [찾기:시각열].
    /// 선언에 없는 표를 물으면 예외다 — <b>재지 않은 것에 답하지 않는다</b>
    /// (조용히 한쪽을 돌려주면 그 환경에서 INSERT 가 터진다).
    /// </summary>
    public SsTimeColumnKind SsTimeColumnsFor(string table)
    {
        if (_ssTime.TryGetValue(table, out var kind)) return kind;
        throw new InvalidOperationException(
            $"{table} 의 시각 열 꼴을 재지 않았습니다 — 타겟에 그 표가 없거나(프로브가 건너뜀), " +
            "mapping_rules.json 의 ssTimeColumns.tables 에 선언이 없습니다. " +
            "표가 실재하는 타겟에 TargetProfile.ProbeAsync 로 다시 재십시오.");
    }

    /// <summary>
    /// 이 표에서 쓸 시각 열 이름([찾기:시각열]). <paramref name="start"/> 가 거짓이면 끝 열.
    /// 두 꼴이 다 있으면(<see cref="SsTimeColumnKind.Both"/>) <b>중단한다</b> — 그 이유는 enum 주석에 있다.
    /// </summary>
    public string SsTimeColumn(string table, bool start)
    {
        var spec = MigrationRules.Model.SsTimeColumns;
        var names = SsTimeColumnsFor(table) switch
        {
            SsTimeColumnKind.Absolute => spec.Absolute,
            SsTimeColumnKind.DayOffsetMicros => spec.DayOffsetMicros,
            _ => throw new InvalidOperationException(
                $"{table} 에 시각 열 두 꼴이 다 있습니다({spec.Absolute[0]} · {spec.DayOffsetMicros[0]}) — " +
                "옛 열을 지우는 단계가 끝나지 않은 중간 상태입니다. 어느 쪽이 정본인지 스키마로는 알 수 없어 중단합니다. " +
                "NAIMS2 의 dbdd_align_261105/50_DropLegacyTimeColumns.sql 을 끝까지 적용한 뒤 다시 시도하십시오."),
        };
        return start ? names[0] : names[1];
    }

    /// <summary>이 표의 시각 열이 <b>절대 시각(datetime2)</b> 인가. 거짓이면 자정 offset μs(bigint).</summary>
    public bool SsTimeIsAbsolute(string table)
    {
        // Both 면 아래 호출이 중단 메시지와 함께 예외를 던진다 — 판정을 한 자리에 모아 둔다.
        _ = SsTimeColumn(table, start: true);
        return SsTimeColumnsFor(table) == SsTimeColumnKind.Absolute;
    }

    /// <summary>
    /// 타겟 DB 에 프로브 컬럼이 실재하는지 재어 세대를 판정한다.
    /// 섞여 있으면 <see cref="MixedSchemaGenerationException"/> — 어느 쪽으로도 가정하지 않는다.
    /// </summary>
    public static async Task<TargetProfile> ProbeAsync(
        string targetConnStr, Action<string>? log = null, CancellationToken ct = default)
    {
        var spec = MigrationRules.Model.SchemaGeneration;
        if (spec.Probes.Count == 0)
            throw new InvalidOperationException(
                "mapping_rules.json 의 schemaGeneration.probes 가 비어 있습니다 — 세대를 판정할 수 없습니다.");

        var results = new List<GenerationProbeResult>();

        await using var cn = new SqlConnection(targetConnStr);
        await cn.OpenAsync(ct);

        await EnsureNaims2Async(cn, spec.Probes.Count, log, ct);

        foreach (var p in spec.Probes)
        {
            ct.ThrowIfCancellationRequested();
            await using var cmd = cn.CreateCommand();
            cmd.CommandText =
                "SELECT COUNT(*) FROM sys.columns c " +
                "JOIN sys.tables t ON t.object_id = c.object_id " +
                "WHERE t.name = @t AND c.name = @c";
            cmd.Parameters.Add(new SqlParameter("@t", p.Table));
            cmd.Parameters.Add(new SqlParameter("@c", p.Column));
            var n = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
            results.Add(new GenerationProbeResult(p.Id, p.Table, p.Column, p.Bundle, n > 0));
        }

        int present = results.Count(r => r.Present);
        log?.Invoke($"[세대] 프로브 {present}/{results.Count}");
        foreach (var r in results)
            log?.Invoke($"    {(r.Present ? "있음" : "없음")}  {r.Table}.{r.Column}  [묶음 {r.Bundle}]");

        // [찾기:시각열] 시각 열 꼴은 세대와 <b>따로</b> 잰다 — 묶음 프로브가 2026-11-05 삭제를 보지 않는다.
        var ssTime = await ProbeSsTimeColumnsAsync(cn, log, ct);

        if (present == results.Count)
        {
            log?.Invoke("[세대] Final1 — 261103 종합묶음 1~7 적용됨");
            return new TargetProfile(SchemaGeneration.Final1, results, ssTime);
        }
        if (present == 0)
        {
            log?.Invoke("[세대] Legacy0 — 묶음 미적용(구세대)");
            return new TargetProfile(SchemaGeneration.Legacy0, results, ssTime);
        }

        // 섞임. 어느 묶음이 빠졌는지 번호로 알려 준다 — "이관해 보고 깨지면 안다" 가 되지 않게.
        var missing = results.Where(r => !r.Present).Select(r => $"묶음 {r.Bundle}({r.Table}.{r.Column})");
        var found = results.Where(r => r.Present).Select(r => $"묶음 {r.Bundle}");
        var msg =
            $"타겟 스키마 세대가 섞여 있습니다(프로브 {present}/{results.Count}). " +
            $"적용됨: {string.Join(", ", found)} / 빠짐: {string.Join(", ", missing)}. " +
            "종합묶음을 적용 순서대로 끝까지 반영한 뒤 다시 시도하세요.";
        log?.Invoke("[세대] 중단 — " + msg);

        if (spec.OnMixed.Equals("fail", StringComparison.OrdinalIgnoreCase))
            throw new MixedSchemaGenerationException(msg, results);

        return new TargetProfile(SchemaGeneration.Legacy0, results, ssTime);
    }

    // [찾기:시각열]
    /// <summary>
    /// 표마다 시각 열 꼴을 <b>열 실재로</b> 잰다(세대와 독립). 한 표에 두 꼴이 다 있으면
    /// <see cref="SsTimeColumnKind.Both"/> — 중간 상태라 이관하지 않고 중단한다(<c>SsTimeColumn</c>).
    /// 어느 쪽도 없으면 그 표는 이관 대상이 아니거나 스키마가 깨진 것이므로 예외로 드러낸다.
    /// </summary>
    private static async Task<List<KeyValuePair<string, SsTimeColumnKind>>> ProbeSsTimeColumnsAsync(
        SqlConnection cn, Action<string>? log, CancellationToken ct)
    {
        var spec = MigrationRules.Model.SsTimeColumns;
        var map = new List<KeyValuePair<string, SsTimeColumnKind>>();
        if (!spec.IsComplete)
        {
            log?.Invoke("[시각열] mapping_rules.json 의 ssTimeColumns 선언이 비어 있어 프로브를 건너뜁니다.");
            return map;
        }

        foreach (var table in spec.Tables)
        {
            ct.ThrowIfCancellationRequested();

            // 표 자체가 없는 타겟도 있다(부분 시뮬레이션 DB 는 표가 30개뿐이다 — 실측).
            //   그 표에 넣을 일이 없으므로 여기서 막지 않고 비워 둔다. 정말 넣으려 하면
            //   SsTimeColumnsFor 가 "재지 않았다" 로 멈춘다 — 조용히 한쪽을 고르지는 않는다.
            if (!await TableExistsAsync(cn, table, ct))
            {
                log?.Invoke($"[시각열] {table} — 타겟에 표가 없어 건너뜁니다.");
                continue;
            }

            bool hasAbs = await ColumnExistsAsync(cn, table, spec.Absolute[0], ct);
            bool hasUs = await ColumnExistsAsync(cn, table, spec.DayOffsetMicros[0], ct);

            if (!hasAbs && !hasUs)
                throw new InvalidOperationException(
                    $"{table} 에 시각 열이 없습니다 — {spec.Absolute[0]} 도 {spec.DayOffsetMicros[0]} 도 없습니다. " +
                    "표는 있는데 두 꼴 다 없으므로 스키마가 온전하지 않습니다(열 이름을 확인하십시오).");

            var kind = hasAbs && hasUs ? SsTimeColumnKind.Both
                     : hasAbs ? SsTimeColumnKind.Absolute
                     : SsTimeColumnKind.DayOffsetMicros;
            map.Add(new KeyValuePair<string, SsTimeColumnKind>(table, kind));

            log?.Invoke(kind switch
            {
                SsTimeColumnKind.Absolute => $"[시각열] {table} — 절대 시각({spec.Absolute[0]}/{spec.Absolute[1]})",
                SsTimeColumnKind.DayOffsetMicros => $"[시각열] {table} — 자정 offset μs({spec.DayOffsetMicros[0]}/{spec.DayOffsetMicros[1]}), 11-05 삭제 미적용",
                _ => $"[시각열] {table} — 두 꼴이 다 있음(11-05 삭제 중간 상태) → 이 표에 넣으려 하면 중단한다(50_DropLegacyTimeColumns.sql 을 끝까지 적용해야 한다)",
            });
        }
        return map;
    }

    private static async Task<bool> TableExistsAsync(SqlConnection cn, string table, CancellationToken ct)
    {
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name = @t";
        cmd.Parameters.Add(new SqlParameter("@t", table));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private static async Task<bool> ColumnExistsAsync(
        SqlConnection cn, string table, string column, CancellationToken ct)
    {
        await using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "SELECT COUNT(*) FROM sys.columns c " +
            "JOIN sys.tables t ON t.object_id = c.object_id " +
            "WHERE t.name = @t AND c.name = @c";
        cmd.Parameters.Add(new SqlParameter("@t", table));
        cmd.Parameters.Add(new SqlParameter("@c", column));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    // [찾기:타겟판정]
    /// <summary>
    /// 세대를 재기 전에 "NAIMS2 DB 인가" 부터 본다. 표가 없는 DB(master 등)를 프로브 0/4 로 읽으면
    /// 구세대로 오판한다(2026-12-01 실측) — 규칙은 <see cref="TargetDatabaseInfo.Classify"/> 하나다.
    /// </summary>
    private static async Task EnsureNaims2Async(SqlConnection cn, int probeCount, Action<string>? log, CancellationToken ct)
    {
        var (probeTables, _, _) = await TargetDatabaseCatalog.CountAsync(cn, null, ct);
        var kind = TargetDatabaseInfo.Classify(cn.Database, probeTables, 0, probeCount);
        if (kind is not (TargetDatabaseKind.System or TargetDatabaseKind.NotNaims2 or TargetDatabaseKind.Foreign)) return;

        var msg = kind == TargetDatabaseKind.Foreign
            ? $"타겟 DB '{cn.Database}' 는 이관 타겟으로 쓰지 않는 DB 입니다 — {TargetDatabaseInfo.ForeignReason(cn.Database)} " +
              "우리 전용 시험 DB 를 지정하세요(mapping_rules.json foreignTargetDatabases)."
            : $"타겟 DB '{cn.Database}' 는 NAIMS2 DB 가 아닙니다(" +
              (kind == TargetDatabaseKind.System ? "시스템 DB 입니다" : "NAIMS2 표가 하나도 없습니다") + "). " +
              "접속문자열의 Database= 를 NAIMS2 DB 로 지정하세요 — [연결 탐색]에서 서버를 고르면 DB 목록이 나옵니다.";
        log?.Invoke("[세대] 중단 — " + msg);
        throw new TargetNotNaims2Exception(msg, Array.Empty<GenerationProbeResult>());
    }

    // ── 세대별 기본값 ─────────────────────────────────────────────

    /// <summary>
    /// 소스에 대응 컬럼이 <b>없을 때</b> 채울 값. 소스에 값이 있으면
    /// <see cref="Transform"/> 이 옮기므로 이 값을 쓰면 안 된다 —
    /// 상수로 덮으면 레거시의 삭제 표시가 되살아난다(11번 N1).
    /// </summary>
    public int? Default(string column)
    {
        foreach (var (col, byGen) in MigrationRules.Model.GenerationDefaults)
        {
            if (!col.Equals(column, StringComparison.OrdinalIgnoreCase)) continue;
            if (byGen.TryGetValue(Generation.ToString(), out var v)) return v;
        }
        return null;
    }

    // ── 컬럼 개명 ─────────────────────────────────────────────────

    /// <summary>
    /// 소스 컬럼명 → 이 세대에서의 타겟 컬럼명. 구세대에서는 개명이 없으므로 그대로 둔다.
    /// </summary>
    public string ResolveColumn(string? targetTable, string sourceColumn)
    {
        if (Generation != SchemaGeneration.Final1) return sourceColumn;
        return MigrationRules.RenamedTarget(targetTable, sourceColumn) ?? sourceColumn;
    }

    // ── 값 변환 ───────────────────────────────────────────────────

    /// <summary>보조정보 blob 코덱 선택자(로그시트/.alg 원본 = 2009).</summary>
    public int SupplementDetSonar => MigrationRules.Model.Supplement.DetSonar;

    /// <summary>해역 이름 → 코드. 클라이언트 SeaAreaCode 와 같은 1기반이라 +1 하지 않는다.</summary>
    public int SeaAreaCode(string? name)
    {
        var sup = MigrationRules.Model.Supplement;
        if (string.IsNullOrWhiteSpace(name)) return sup.SeaAreaDefault;
        var key = name.Trim();
        foreach (var (k, v) in sup.SeaAreaFromName)
            if (k.Equals(key, StringComparison.Ordinal)) return v;
        foreach (var (k, v) in sup.SeaAreaFromName)
            if (key.Contains(k, StringComparison.Ordinal)) return v;
        return sup.SeaAreaDefault;
    }

    /// <summary>
    /// 타겟 컬럼 값 변환을 한 번 적용한다. 구세대에서는 아무것도 하지 않는다.
    ///
    /// <para><b>멱등이 아니다</b> — 한 값에 두 번 걸지 마라. 호출 지점은 한 곳이다.</para>
    /// </summary>
    /// <param name="onForbidden">금지값을 만났을 때 알림(없으면 예외를 던진다).</param>
    public object? Transform(string targetTable, string targetColumn, object? raw,
                             Action<string>? onForbidden = null)
    {
        if (Generation != SchemaGeneration.Final1) return raw;
        if (raw is null || raw is DBNull) return raw;      // NULL 은 NULL (묶음 규약)

        var rule = MigrationRules.ValueTransform(targetTable, targetColumn);
        if (rule == null) return raw;

        switch (rule.Kind.ToLowerInvariant())
        {
            case "scale":
                return ToDouble(raw) is double d ? d * rule.Factor : raw;

            case "plus1":
                return ToLong(raw) is long p ? p + 1 : raw;

            case "map":
                return MapValue(targetTable, targetColumn, raw, rule, onForbidden);

            default:
                return raw;
        }
    }

    /// <summary>값맵 규칙: 금지값 → 알림/예외, 대응값 → 그 값, 그 밖은 통과 규칙이면 그대로, 아니면 알림/예외.</summary>
    private static object? MapValue(string targetTable, string targetColumn, object raw,
                                    RuleValueTransform rule, Action<string>? onForbidden)
    {
        if (ToLong(raw) is not long v) return raw;
        if (rule.Forbid.Contains(v))
            return Reject($"{targetTable}.{targetColumn}: 종전값 {v} 는 이 열에서 쓰이지 않는 값입니다 " +
                          $"({rule.Note}). 소스를 확인하세요.", raw, onForbidden);
        if (rule.Map.TryGetValue(v.ToString(), out var mapped)) return mapped;
        if (rule.Passthrough) return raw;
        return Reject($"{targetTable}.{targetColumn}: 종전값 {v} 에 대응하는 최종값이 규칙에 없습니다 " +
                      $"({rule.Note}). mapping_rules.json 의 valueTransforms 를 확인하세요.", raw, onForbidden);
    }

    /// <summary>알림 처리기가 있으면 알리고 원값을 돌려주고, 없으면 예외를 던진다.</summary>
    private static object Reject(string msg, object raw, Action<string>? onForbidden)
    {
        if (onForbidden == null) throw new InvalidDataException(msg);
        onForbidden(msg);
        return raw;
    }

    // ── 값 영역(규격 enum) ───────────────────────────────────────
    //   [찾기:세대] Transform 과 달리 <b>세대를 보지 않는다.</b> 아래 두 열은 261103 묶음 SQL 이
    //   건드린 적이 없고(실측 2026-11-04: enum_final·enum_plus1 어느 SQL 에도 없다),
    //   0 은 구세대에서도 규격 밖이었다. 세대로 가르면 구세대 DB 에 계속 0 을 넣게 된다.

    /// <summary>
    /// 값을 규격 enum 영역으로 정규화한다. 값이 없으면 그 열의 "미상" 값을 돌려준다.
    ///
    /// <para>
    /// 영역 밖 값은 <b>조용히 넘기지 않는다</b> — <paramref name="onForbidden"/> 이 있으면 알리고
    /// 미상으로 대체하고, 없으면 예외를 던진다. 0 을 그대로 적재하면 DB 는 받아 주지만
    /// 클라이언트가 「결함(0)」으로 전시한다(2026-11-03 enum DEFAULT 0 규칙).
    /// </para>
    /// </summary>
    /// <param name="targetTable">타겟 표 이름.</param>
    /// <param name="targetColumn">타겟 컬럼 이름.</param>
    /// <param name="raw">소스에서 온 값(null 이면 미상).</param>
    /// <param name="onForbidden">영역 밖 값을 만났을 때 알림(없으면 예외).</param>
    /// <returns>그 열에 적법한 값.</returns>
    public int Coerce(string targetTable, string targetColumn, object? raw,
                      Action<string>? onForbidden = null)
    {
        var dom = Domain(targetTable, targetColumn);
        if (raw is null or DBNull) return (int)dom.Unknown;

        if (ToLong(raw) is not long v)
        {
            var bad = $"{targetTable}.{targetColumn}: 값 '{raw}' 을 정수로 읽을 수 없습니다 " +
                      $"(규격 {dom.Spec}). 소스를 확인하세요.";
            if (onForbidden != null) { onForbidden(bad); return (int)dom.Unknown; }
            throw new InvalidDataException(bad);
        }

        if (dom.Allowed.Contains(v)) return (int)v;
        if (dom.Map.TryGetValue(v.ToString(), out var mapped)) return (int)mapped;

        var msg = $"{targetTable}.{targetColumn}: 값 {v} 는 규격 {dom.Spec} 의 영역 " +
                  $"({string.Join("·", dom.Allowed)}) 밖입니다 ({dom.Note}). " +
                  $"mapping_rules.json 의 enumDomains 를 확인하세요.";
        if (onForbidden != null) { onForbidden(msg); return (int)dom.Unknown; }
        throw new InvalidDataException(msg);
    }

    /// <summary>
    /// 레거시 텍스트 코드("AI"·"TR")를 규격 값으로 바꾼다. 빈 값이나 모르는 텍스트는 미상이다.
    ///
    /// <para>
    /// 레거시 이벤트 리스트는 고정폭 3칸에 코드를 담는데, 그 칸이 비어 있는 행이 실재한다.
    /// 그래서 모르는 텍스트는 예외가 아니라 <b>미상</b> 으로 적재한다 — 규격에 그 값이 있다.
    /// </para>
    /// </summary>
    /// <param name="targetTable">타겟 표 이름.</param>
    /// <param name="targetColumn">타겟 컬럼 이름.</param>
    /// <param name="text">레거시 텍스트 코드(null·공백 허용).</param>
    /// <returns>그 열에 적법한 값.</returns>
    public int CoerceFromText(string targetTable, string targetColumn, string? text)
    {
        var dom = Domain(targetTable, targetColumn);
        if (string.IsNullOrWhiteSpace(text)) return (int)dom.Unknown;

        var key = text.Trim();
        foreach (var (k, v) in dom.FromText)
            if (k.Equals(key, StringComparison.OrdinalIgnoreCase)) return (int)v;

        return (int)dom.Unknown;
    }

    /// <summary>영역 정의를 꺼낸다. 없으면 SSOT 누락이므로 조용히 넘기지 않는다.</summary>
    private static RuleEnumDomain Domain(string targetTable, string targetColumn) =>
        MigrationRules.EnumDomain(targetTable, targetColumn)
        ?? throw new InvalidDataException(
            $"{targetTable}.{targetColumn}: mapping_rules.json 의 enumDomains 에 값 영역이 없습니다.");

    private static double? ToDouble(object v) =>
        v is null || v is DBNull ? null
        : double.TryParse(Convert.ToString(v), System.Globalization.NumberStyles.Any,
                          System.Globalization.CultureInfo.InvariantCulture, out var d)
          ? d : Convert.ToDouble(v);

    private static long? ToLong(object v)
    {
        if (v is null || v is DBNull) return null;
        if (v is bool b) return b ? 1L : 0L;
        try { return Convert.ToInt64(v); } catch { return null; }
    }
}
