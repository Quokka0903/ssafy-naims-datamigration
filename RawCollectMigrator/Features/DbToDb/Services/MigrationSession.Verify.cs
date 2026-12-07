using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

// Commit 뒤 사후 검증(행수 항등식 · ID 짝 · FK 무결성 · 이름 판독 · 파생 자식 · 멱등 재검증).
public sealed partial class MigrationSession
{
    /// <summary>커밋 직전의 타겟 표별 최대 RECORD_ID — 사후 검증이 「이번에 넣은 행」만 보게 하는 경계(없으면 표 전체).</summary>
    private Dictionary<string, long>? _idsBeforeCommit;

    // ════════════════════════════════════════════════════════════
    //  사후 검증
    // ════════════════════════════════════════════════════════════

    /// <summary>사후 검증 결과.</summary>
    public sealed class VerifyResult
    {
        public List<string> Lines { get; } = new();
        public List<string> Problems { get; } = new();
        public bool Ok => Problems.Count == 0;
    }

    /// <summary>
    /// 커밋 결과가 실제로 성립하는지 타겟에서 확인한다.
    ///   ① 행수 항등식   : 소스행 = 적재 + 재사용 + 스킵
    ///   ② ID 짝 완전성  : IdPairs 수 vs 적재+재사용
    ///   ③ FK 무결성     : 자식의 REF_*_ID 가 부모에 실재하는가
    ///   ④ 이름 복호     : 타겟 이름 컬럼이 읽을 수 있는 문자열인가(값은 기록하지 않는다)
    ///   ⑤ 파생 자식     : STD_AI_SNIPPET 대비 STD_AI_SPECTROGRAM 수
    /// </summary>
    private async Task<VerifyResult> VerifyAsync(MigrationReport rep, CancellationToken ct)
    {
        var v = new VerifyResult();
        var plans = MigrationPlan.BuildOrder(MigrationPlan.Defaults());
        var tgtBySrc = plans.ToDictionary(p => p.SourceTable, p => p.TargetTable, StringComparer.OrdinalIgnoreCase);

        CheckRowIdentity(rep, v);
        NoteIdPairs(rep, v);

        // ③ ~ ⑤ 타겟 조회
        try
        {
            await using var cn = new SqlConnection(_base.TargetConnStr);
            await cn.OpenAsync(ct);
            await CheckForeignKeysAsync(cn, plans, tgtBySrc, v, _idsBeforeCommit, ct);
            await CheckNameReadabilityAsync(cn, v, _idsBeforeCommit, ct);
            await CheckDerivedChildrenAsync(cn, v, _idsBeforeCommit, ct);
        }
        catch (Exception ex)
        {
            var msg = "타겟 검증 조회 실패 — " + ExceptionText.Describe(ex);
            v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
        }

        await RecheckIdempotencyAsync(v, ct);

        v.Lines.Add(v.Ok ? "★ 사후 검증 통과" : $"‼ 사후 검증 문제 {v.Problems.Count}건 — 위 항목을 확인하세요.");
        return v;
    }

    /// <summary>① 행수 항등식: 소스 행 = 적재 + 재사용 + 스킵.</summary>
    private static void CheckRowIdentity(MigrationReport rep, VerifyResult v)
    {
        // ① 행수 항등식
        foreach (var t in rep.Tables.Where(t => !t.Blocked))
        {
            int accounted = t.Inserted + t.Reused + t.Skipped;
            if (t.SourceRows != accounted)
            {
                var msg = $"행수 불일치 {t.Source}: 소스 {t.SourceRows} ≠ 적재{t.Inserted}+재사용{t.Reused}+스킵{t.Skipped}={accounted}";
                v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
            }
        }
        if (v.Problems.Count == 0) v.Lines.Add($"✓ 행수 항등식 — {rep.Tables.Count}개 테이블 전부 일치");
    }

    /// <summary>② ID 짝 완전성(정보로만).</summary>
    private static void NoteIdPairs(MigrationReport rep, VerifyResult v)
    {
        // ② ID 짝 완전성 (부모단위 스킵은 RECORD_ID 를 모르므로 부족할 수 있다 — 정보로만)
        foreach (var t in rep.Tables.Where(t => !t.Blocked))
        {
            int expect = t.Inserted + t.Reused;
            if (t.IdPairs.Count < expect)
                v.Lines.Add($"· ID 짝 {t.Source}: {t.IdPairs.Count}/{expect} " +
                            "(부모단위 스킵·링크 재사용은 타겟 RECORD_ID 를 모릅니다 — 정상)");
        }
    }

    /// <summary>③ FK 무결성: 자식의 REF_*_ID 가 부모에 실재하는가.</summary>
    private static async Task CheckForeignKeysAsync(
        SqlConnection cn, List<TablePlan> plans, Dictionary<string, string> tgtBySrc, VerifyResult v,
        IReadOnlyDictionary<string, long>? since, CancellationToken ct)
    {
        int fkChecked = 0, fkBad = 0, fkNotChecked = 0;
        var legacyOrphans = new List<string>();
        foreach (var p in plans)
        {
            if (p.TargetTable.StartsWith('(')) continue;
            foreach (var fk in p.ForeignKeys)
            {
                if (!tgtBySrc.TryGetValue(fk.ParentSourceTable, out var parentTgt)) continue;
                if (parentTgt.StartsWith('(')) continue;
                try
                {
                    await using var cmd = cn.CreateCommand();
                    cmd.CommandText = OrphanCountSql(p.TargetTable, fk.TargetColumn, parentTgt, NewRowsOnly(since, p.TargetTable));
                    cmd.CommandTimeout = 120;
                    var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    fkChecked++;
                    if (n > 0)
                    {
                        fkBad++;
                        var msg = $"FK 고아 {p.TargetTable}.{fk.TargetColumn} → {parentTgt}: {n}건";
                        v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
                    }
                    // 참고용 부가 질의 — 실패해도 위에서 센 이번 이관의 고아 건수를 가리지 않고, 문제로도 올리지 않는다.
                    if (since != null && since.ContainsKey(p.TargetTable))
                        await NoteLegacyOrphansAsync(cn, p.TargetTable, fk.TargetColumn, parentTgt, since[p.TargetTable], legacyOrphans, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    fkNotChecked++;
                    NoteVerifyQueryFailure(ex, $"FK 검사 {p.TargetTable}.{fk.TargetColumn} → {parentTgt}", v);
                }
            }
        }
        if (fkBad == 0)
            v.Lines.Add($"✓ FK 무결성 — {fkChecked}개 관계 검사, 이번 이관이 넣은 행의 고아 0건" +
                        (fkNotChecked > 0 ? $" (검사하지 못한 관계 {fkNotChecked}개 — 위 항목 참조)" : ""));
        foreach (var line in legacyOrphans) v.Lines.Add(line);
    }

    /// <summary>④ 이름 복호 판독(값은 기록하지 않는다).</summary>
    private static async Task CheckNameReadabilityAsync(
        SqlConnection cn, VerifyResult v, IReadOnlyDictionary<string, long>? since, CancellationToken ct)
    {
        // ④ 이름 복호 판독 (값은 기록하지 않는다 — 보고서 파일에 실명이 남지 않게)
        foreach (var (tbl, col) in new[]
        {
            ("STD_CLASSES", "CLASS_NAME"),
            ("STD_VESSEL_DATA", "VESSEL_NAME"),
            ("STD_ACTV_SONAR", "SONAR_NAME"),
            ("STD_TRANSIENT", "TR_NAME"),
        })
        {
            try
            {
                await using var cmd = cn.CreateCommand();
                cmd.CommandText = $"SELECT TOP 50 [{col}] FROM [{tbl}] WHERE [{col}] IS NOT NULL{NewRowsOnly(since, tbl)} ORDER BY RECORD_ID DESC";
                cmd.CommandTimeout = 60;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                int total = 0, readable = 0;
                while (await r.ReadAsync(ct))
                {
                    total++;
                    if (IsReadable(Convert.ToString(r.GetValue(0)))) readable++;
                }
                if (total == 0)
                {
                    v.Lines.Add($"· 이름 판독 {tbl}.{col}: 표본 없음" + (since != null && since.ContainsKey(tbl) ? " (이번 이관이 새로 넣은 행 없음)" : ""));
                    continue;
                }
                double rate = (double)readable / total;
                if (rate < 0.9)
                {
                    var msg = $"이름 판독 {tbl}.{col}: {readable}/{total} ({rate:P0}) — 복호 실패 의심";
                    v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
                }
                else v.Lines.Add($"✓ 이름 판독 {tbl}.{col}: {readable}/{total} ({rate:P0})");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { NoteVerifyQueryFailure(ex, $"이름 판독 {tbl}.{col}", v); }
        }
    }

    /// <summary>⑤ 파생 자식(AI 스니펫 : 스펙트로그램).</summary>
    private static async Task CheckDerivedChildrenAsync(
        SqlConnection cn, VerifyResult v, IReadOnlyDictionary<string, long>? since, CancellationToken ct)
    {
        // ⑤ 파생 자식 (AI 스니펫 : 스펙트로그램)
        try
        {
            await using var c1 = cn.CreateCommand();
            c1.CommandText = DerivedChildCountSql(since);
            await using var r1 = await c1.ExecuteReaderAsync(ct);
            if (await r1.ReadAsync(ct))
            {
                long snip = Convert.ToInt64(r1.GetValue(0)), spec = Convert.ToInt64(r1.GetValue(1));
                string scope = since != null && since.ContainsKey("STD_AI_SNIPPET") ? "이번 이관이 넣은 " : "";
                if (spec < snip)
                    v.Lines.Add($"⚠ 파생 자식 — {scope}AI 스니펫 {snip} / 스펙트로그램 {spec} " +
                                "(기준식별은 스펙트로그램이 있어야 스니펫을 전시합니다)");
                else v.Lines.Add($"✓ 파생 자식 — {scope}AI 스니펫 {snip} / 스펙트로그램 {spec}");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { NoteVerifyQueryFailure(ex, "파생 자식 검사", v); }
    }

    /// <summary>⑥ 멱등 재검증(옵션) — Trial 을 한 번 더 돌려 "적재 0 / 재사용 전량" 인지 본다.</summary>
    private async Task RecheckIdempotencyAsync(VerifyResult v, CancellationToken ct)
    {
        // ⑥ 멱등 재검증 (옵션) — Trial 을 한 번 더 돌려 "적재 0 / 재사용 전량" 인지 본다.
        if (_sopt.VerifyIdempotencyByRerun)
        {
            _log("  · 멱등 재검증 — Trial 재실행(INSERT 후 롤백)");
            var again = await new DbToDbExecutor(_base.CloneWith(RunMode.Trial), _ => { }).RunAsync(ct);
            if (again.TotalInserted > 0)
            {
                var msg = $"멱등 재검증 실패 — 재실행에서 {again.TotalInserted}건이 다시 적재 대상으로 잡힙니다(중복 위험)";
                v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
            }
            else v.Lines.Add($"✓ 멱등 재검증 — 재실행 적재 0 / 재사용 {again.TotalReused:N0}");
        }
    }

    // [NAIMS-ISSUE:VERIFY-SCOPE]
    /// <summary>
    /// 이번 실행이 <b>새로 넣은 행</b>만 보는 조건(" AND RECORD_ID &gt; 커밋 전 최대값"). 경계가 없으면 빈 문자열(표 전체).
    /// 예전 사후 검증은 표 전체를 훑어, 이관 전부터 타겟에 있던 행(다른 출처의 데이터 · 기준본)의 고아 FK·빈 이름을
    /// 「이번 이관의 문제 N건」으로 띄웠다 — 실측: 이번 이관은 스니펫·링크 15행만 넣었는데 문제 5건이 전부 기존 행이었다.
    /// 그러면 운영자는 검증을 믿지 않게 된다. IDENTITY 는 단조 증가라 커밋 전 최대값보다 큰 RECORD_ID 가 이번에 넣은 행이다.
    /// </summary>
    internal static string NewRowsOnly(IReadOnlyDictionary<string, long>? since, string table, string alias = "")
    {
        if (since == null || !since.TryGetValue(table, out var max)) return "";
        var col = alias.Length > 0 ? alias + ".RECORD_ID" : "RECORD_ID";
        return $" AND {col} > {max}";
    }

    /// <summary>자식 FK 값이 부모에 없는 행 수를 세는 질의(0 은 「참조 없음」이라 제외). <paramref name="extra"/> 는 행 범위 조건.</summary>
    internal static string OrphanCountSql(string table, string column, string parent, string extra) =>
        $"SELECT COUNT(*) FROM [{table}] c " +
        $"WHERE c.[{column}] IS NOT NULL AND c.[{column}] <> 0 " +
        $"AND NOT EXISTS (SELECT 1 FROM [{parent}] pp WHERE pp.RECORD_ID = c.[{column}])" +
        extra.Replace("RECORD_ID", "c.RECORD_ID");

    /// <summary>파생 자식 검사 질의: 범위가 있으면 이번에 넣은 AI 스니펫과 그 스펙트로그램만 센다.</summary>
    internal static string DerivedChildCountSql(IReadOnlyDictionary<string, long>? since) =>
        since != null && since.TryGetValue("STD_AI_SNIPPET", out var max)
            ? $"SELECT (SELECT COUNT(*) FROM STD_AI_SNIPPET WHERE RECORD_ID > {max}), " +
              $"(SELECT COUNT(DISTINCT s.REF_STD_AI_SNIPPET_ID) FROM STD_AI_SPECTROGRAM s " +
              $"WHERE s.REF_STD_AI_SNIPPET_ID IN (SELECT RECORD_ID FROM STD_AI_SNIPPET WHERE RECORD_ID > {max}))"
            : "SELECT (SELECT COUNT(*) FROM STD_AI_SNIPPET), (SELECT COUNT(*) FROM STD_AI_SPECTROGRAM)";

    /// <summary>
    /// 이관 전부터 있던 행의 고아 FK 는 문제로 올리지 않고 정보 줄로만 남긴다(이번 이관과 무관하다는 것을 밝혀 둔다).
    /// 참고용 질의라 실패(시간 초과 등)해도 정보 줄 하나로만 남기고 검증 결과(문제 목록)를 바꾸지 않는다.
    /// </summary>
    private static async Task NoteLegacyOrphansAsync(
        SqlConnection cn, string table, string column, string parent, long max, List<string> lines, CancellationToken ct)
    {
        try
        {
            await using var cmd = cn.CreateCommand();
            cmd.CommandText = OrphanCountSql(table, column, parent, $" AND RECORD_ID <= {max}");
            cmd.CommandTimeout = 120;
            var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            if (n > 0)
                lines.Add($"· 이관 전부터 있던 고아 {table}.{column} → {parent}: {n}건 (이번 이관과 무관 — 참고)");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            lines.Add($"· 이관 전부터 있던 고아 {table}.{column} → {parent}: 확인하지 못함(참고용 — 이번 이관 판정과 무관): {ex.Message}");
        }
    }

    /// <summary>
    /// 커밋 <b>직전</b>의 타겟 표별 최대 RECORD_ID(없으면 0). 사후 검증이 「이번에 넣은 행」을 가르는 경계다.
    /// 읽지 못하면 null — 그때는 종전처럼 표 전체를 검사한다(검증을 건너뛰는 것보다 낫다).
    /// </summary>
    private async Task<Dictionary<string, long>?> ReadMaxRecordIdsAsync(CancellationToken ct)
    {
        try
        {
            var plans = MigrationPlan.BuildOrder(MigrationPlan.Defaults());
            var tables = plans.Select(p => p.TargetTable)
                .Concat(plans.Where(p => p.DerivedChild != null).Select(p => p.DerivedChild!.TargetTable))
                .Where(t => !t.StartsWith('(')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            await using var cn = new SqlConnection(_base.TargetConnStr);
            await cn.OpenAsync(ct);
            foreach (var t in tables)
            {
                // 표 하나가 없거나(세대 차이) RECORD_ID 가 없어도 나머지 표의 경계는 살린다 — 그 표만 표 전체를 검사한다.
                try
                {
                    await using var cmd = cn.CreateCommand();
                    cmd.CommandText = $"SELECT ISNULL(MAX(RECORD_ID), 0) FROM [{t}]";
                    cmd.CommandTimeout = 60;
                    map[t] = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                }
                catch (OperationCanceledException) { throw; }
                catch (SqlException ex) when (ex.Number is 207 or 208)
                {
                    _log($"  ! 커밋 전 최대 RECORD_ID: {t} 를 읽지 못했습니다(표 또는 RECORD_ID 없음) — 이 표는 표 전체를 검사합니다.");
                }
            }
            return map;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _log("  ! 커밋 전 최대 RECORD_ID 를 읽지 못했습니다 — 사후 검증이 표 전체를 검사합니다(기존 행의 문제도 섞여 보일 수 있음): " + ExceptionText.Describe(ex));
            return null;
        }
    }

    // [NAIMS-ISSUE:VERIFY-SWALLOW]
    /// <summary>
    /// 사후 검증의 타겟 질의가 실패했을 때의 처리. 예전에는 모든 실패를 삼켜 「검사했다」는 줄만 남았다 —
    /// 시간 초과·권한·연결 끊김으로 검사가 <b>실행되지 못한</b> 것도 조용히 통과로 보였다.
    /// 타겟에 그 표·컬럼이 없는 경우(SQL 207·208)만 정상적인 건너뜀으로 알리고, 나머지는 검증 문제로 올린다
    /// (「확인하지 못함」은 「문제 없음」이 아니다). 취소는 호출부가 먼저 다시 던진다.
    /// </summary>
    internal static void NoteVerifyQueryFailure(Exception ex, string what, VerifyResult v)
    {
        if (ex is SqlException { Number: 207 or 208 })
        {
            v.Lines.Add($"· {what}: 건너뜀 — 타겟에 해당 표·컬럼이 없습니다");
            return;
        }
        var msg = $"{what}: 확인하지 못함 — {ExceptionText.Describe(ex)}";
        v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
    }

    /// <summary>문자열이 사람이 읽을 수 있는 형태인지(제어문자·치환문자 비율로 판정).</summary>
    internal static bool IsReadable(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        int bad = s.Count(ch => char.IsControl(ch) || ch == '�');
        return bad == 0 && s.Trim().Length > 0;
    }
}
