using System.Data.Common;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:연결탐색] [찾기:DB선택]
/// <summary>
/// 접속 판정(D층)에 성공한 뒤 "그 안에 무엇이 있나" 를 한 줄로 요약한다(읽기 전용).
///
/// <para><b>왜 (2026-12-01).</b> 탐색이 서버까지만 알려 줘서, 서버를 고른 뒤 어느 DB·스키마가 이관 대상인지는
/// 사람이 따로 알아내야 했다. 그 틈에 타겟이 master 가 됐다. 접속에 성공하면 곧바로 보여 준다:</para>
/// <list type="bullet">
///   <item><description>Oracle — 레거시 표(이관 계획의 소스 표)를 가진 스키마와 그 개수. 접속 계정의 스키마를 표시한다
///   (이관기는 접속 계정 스키마의 표를 읽는다).</description></item>
///   <item><description>MsSQL — NAIMS2 DB 개수와 세대(<see cref="TargetDatabaseCatalog"/> 와 같은 판정).</description></item>
/// </list>
/// 요약 실패는 접속 판정을 깨지 않는다 — 접속 성공은 그대로 두고 "요약 불가" 만 덧붙인다.
/// </summary>
public static partial class EndpointDiscovery
{
    private static async Task<string> SummarizeAsync(
        DbEndpoint ep, DbConnectionMode mode, string connStr, DbConnection cn, string user, CancellationToken ct)
    {
        // 접속 판정의 8초 제한과 따로 잰다 — 요약이 느리다고 "접속 성공" 이 "응답 시간 초과" 로 뒤집히면 안 된다.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(20000);
        try
        {
            if (ep.Kind == DbProviderKind.Oracle) return await SummarizeOracleAsync(cn, user, cts.Token);
            if (mode == DbConnectionMode.Direct) return await SummarizeMsSqlAsync(connStr, cts.Token);
            return "";   // MsSQL ODBC 는 DB 목록 조회를 다이렉트로만 한다(타겟은 다이렉트 전용)
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "요약 시간 초과(20초)";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return "요약 불가: " + FirstLine(ex.Message);
        }
    }

    private static async Task<string> SummarizeOracleAsync(DbConnection cn, string user, CancellationToken ct)
    {
        var legacy = MigrationPlan.Defaults().Select(p => p.SourceTable)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        using var cmd = cn.CreateCommand();
        // 표 이름은 이관 계획에서 온 고정 목록이다(사용자 입력 아님).
        cmd.CommandText =
            "SELECT owner, COUNT(*) FROM all_tables WHERE table_name IN (" +
            string.Join(", ", legacy.Select(t => "'" + t.ToUpperInvariant().Replace("'", "''") + "'")) +
            ") GROUP BY owner ORDER BY COUNT(*) DESC, owner";
        var parts = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var owner = Convert.ToString(r.GetValue(0)) ?? "";
            var n = Convert.ToInt32(r.GetValue(1));
            var mine = owner.Equals(user, StringComparison.OrdinalIgnoreCase) ? "(접속 계정)" : "";
            parts.Add($"{owner}{mine} {n}/{legacy.Count}");
        }
        return parts.Count == 0
            ? "레거시 표를 가진 스키마 없음(이 계정에서 보이는 범위)"
            : "레거시 스키마: " + string.Join(" · ", parts);
    }

    private static async Task<string> SummarizeMsSqlAsync(string connStr, CancellationToken ct)
    {
        var dbs = await TargetDatabaseCatalog.ListAsync(connStr, ct);
        int f1 = dbs.Count(d => d.Kind == TargetDatabaseKind.Final1);
        int l0 = dbs.Count(d => d.Kind == TargetDatabaseKind.Legacy0);
        int blocked = dbs.Count(d => d.Kind == TargetDatabaseKind.Foreign);
        var names = string.Join(", ", dbs.Where(d => d.CanUseAsTarget).Select(d => d.Name).Take(6));
        return $"NAIMS2 DB {f1 + l0}개(신세대 {f1} · 구세대 {l0}" +
               (blocked > 0 ? $" · 다른 용도라 막음 {blocked}" : "") + ")" +
               (names.Length > 0 ? " — " + names : "") + " · [타겟으로 사용]에서 고릅니다";
    }
}
