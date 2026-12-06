using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:리그중단]
/// <summary>
/// 리그 — 실행 도중 <b>취소</b>하면 ① 타겟 행 수가 그대로이고(롤백) ② 「중단」 보고서가 남는지.
/// Trial(어차피 롤백) 로 돌려 쓰기 위험이 없다. 켜는 법·차단 규칙은 <see cref="DbToDbRigCommitTests"/> 와 같다
/// (<c>NAIMS_RIG=1</c> + <c>NAIMS_RIG_COMMIT=1</c> · localhost · NAIMS2_MigTest_*/MigVerify_*).
/// </summary>
public sealed class DbToDbRigAbortTests
{
    private readonly ITestOutputHelper _out;
    public DbToDbRigAbortTests(ITestOutputHelper output) => _out = output;

    private static string? SrcConn => Environment.GetEnvironmentVariable("NAIMS_TEST_SRC_CONN");
    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");

    private static async Task<long> TotalRowsAsync(string conn)
    {
        await using var cn = new SqlConnection(conn);
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "SELECT ISNULL(SUM(p.rows), 0) FROM sys.partitions p JOIN sys.tables t ON t.object_id = p.object_id " +
            "WHERE p.index_id IN (0, 1) AND t.is_ms_shipped = 0";
        cmd.CommandTimeout = 300;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    [SkippableFact]
    public async Task Rig_cancel_midway_rolls_back_and_leaves_an_abort_report()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("NAIMS_RIG") == "1" &&
                   Environment.GetEnvironmentVariable("NAIMS_RIG_COMMIT") == "1", "NAIMS_RIG=1 과 NAIMS_RIG_COMMIT=1 필요");
        Skip.If(string.IsNullOrEmpty(SrcConn), "NAIMS_TEST_SRC_CONN 미설정");
        var refuse = DbToDbRigCommitTests.RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);

        await CryptoContext.DiscoverOracleCryptoAsync(SrcConn!, DbConnectionMode.Odbc, _ => { });
        var opt = new DbToDbOptions
        {
            SourceKind = DbProviderKind.Oracle, SourceMode = DbConnectionMode.Odbc,
            SourceConnStr = SrcConn!, TargetConnStr = DstConn!, Mode = RunMode.Trial, UseDecryption = true,
        };

        var logs = Path.Combine(AppContext.BaseDirectory, "logs");
        var started = DateTime.Now.AddSeconds(-1);
        long before = await TotalRowsAsync(DstConn!);

        using var cts = new CancellationTokenSource();
        var firstTableLogged = new TaskCompletionSource();
        string? trigger = null;
        // 표 하나가 끝난 줄(「소스 → 타겟: …」)이 나오면 트랜잭션 안이다 — 그때 취소한다.
        var ex = new DbToDbExecutor(opt, line =>
        {
            if (line.StartsWith("  ", StringComparison.Ordinal) && line.Contains('→') && line.Contains("STD_", StringComparison.Ordinal))
            { trigger ??= line.Trim(); firstTableLogged.TrySetResult(); }
        });
        var run = ex.RunAsync(cts.Token);
        await Task.WhenAny(firstTableLogged.Task, Task.Delay(TimeSpan.FromSeconds(60)));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        long after = await TotalRowsAsync(DstConn!);
        var reports = Directory.Exists(logs)
            ? Directory.GetFiles(logs, "dbtodb_report_*.txt").Where(f => File.GetLastWriteTime(f) >= started).ToArray()
            : Array.Empty<string>();
        var aborted = reports.Where(f => File.ReadAllText(f).Contains("[중단]", StringComparison.Ordinal)).ToArray();
        _out.WriteLine($"취소 계기 줄: {trigger}");
        _out.WriteLine($"타겟 행 합계 {before:N0} → {after:N0} · 이번에 쓴 보고서 {reports.Length}개 · 중단 보고서 {aborted.Length}개");

        Assert.Equal(before, after);
        Assert.Single(aborted);
        Assert.Contains("사용자 취소", File.ReadAllText(aborted[0]));
    }
}
