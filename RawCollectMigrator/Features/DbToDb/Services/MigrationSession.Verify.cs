using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

// Commit 뒤 사후 검증(행수 항등식 · ID 짝 · FK 무결성 · 이름 판독 · 파생 자식 · 멱등 재검증).
public sealed partial class MigrationSession
{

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
            await CheckForeignKeysAsync(cn, plans, tgtBySrc, v, ct);
            await CheckNameReadabilityAsync(cn, v, ct);
            await CheckDerivedChildrenAsync(cn, v, ct);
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
        SqlConnection cn, List<TablePlan> plans, Dictionary<string, string> tgtBySrc, VerifyResult v, CancellationToken ct)
    {
        int fkChecked = 0, fkBad = 0, fkNotChecked = 0;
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
                    cmd.CommandText =
                        $"SELECT COUNT(*) FROM [{p.TargetTable}] c " +
                        $"WHERE c.[{fk.TargetColumn}] IS NOT NULL AND c.[{fk.TargetColumn}] <> 0 " +
                        $"AND NOT EXISTS (SELECT 1 FROM [{parentTgt}] pp WHERE pp.RECORD_ID = c.[{fk.TargetColumn}])";
                    cmd.CommandTimeout = 120;
                    var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
                    fkChecked++;
                    if (n > 0)
                    {
                        fkBad++;
                        var msg = $"FK 고아 {p.TargetTable}.{fk.TargetColumn} → {parentTgt}: {n}건";
                        v.Problems.Add(msg); v.Lines.Add("✗ " + msg);
                    }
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
            v.Lines.Add($"✓ FK 무결성 — {fkChecked}개 관계 검사, 고아 0건" +
                        (fkNotChecked > 0 ? $" (검사하지 못한 관계 {fkNotChecked}개 — 위 항목 참조)" : ""));
    }

    /// <summary>④ 이름 복호 판독(값은 기록하지 않는다).</summary>
    private static async Task CheckNameReadabilityAsync(SqlConnection cn, VerifyResult v, CancellationToken ct)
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
                cmd.CommandText = $"SELECT TOP 50 [{col}] FROM [{tbl}] WHERE [{col}] IS NOT NULL ORDER BY RECORD_ID DESC";
                cmd.CommandTimeout = 60;
                await using var r = await cmd.ExecuteReaderAsync(ct);
                int total = 0, readable = 0;
                while (await r.ReadAsync(ct))
                {
                    total++;
                    if (IsReadable(Convert.ToString(r.GetValue(0)))) readable++;
                }
                if (total == 0) { v.Lines.Add($"· 이름 판독 {tbl}.{col}: 표본 없음"); continue; }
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
    private static async Task CheckDerivedChildrenAsync(SqlConnection cn, VerifyResult v, CancellationToken ct)
    {
        // ⑤ 파생 자식 (AI 스니펫 : 스펙트로그램)
        try
        {
            await using var c1 = cn.CreateCommand();
            c1.CommandText = "SELECT (SELECT COUNT(*) FROM STD_AI_SNIPPET), (SELECT COUNT(*) FROM STD_AI_SPECTROGRAM)";
            await using var r1 = await c1.ExecuteReaderAsync(ct);
            if (await r1.ReadAsync(ct))
            {
                long snip = Convert.ToInt64(r1.GetValue(0)), spec = Convert.ToInt64(r1.GetValue(1));
                if (spec < snip)
                    v.Lines.Add($"⚠ 파생 자식 — AI 스니펫 {snip} / 스펙트로그램 {spec} " +
                                "(기준식별은 스펙트로그램이 있어야 스니펫을 전시합니다)");
                else v.Lines.Add($"✓ 파생 자식 — AI 스니펫 {snip} / 스펙트로그램 {spec}");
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
    private static bool IsReadable(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        int bad = s.Count(ch => char.IsControl(ch) || ch == '�');
        return bad == 0 && s.Trim().Length > 0;
    }
}
