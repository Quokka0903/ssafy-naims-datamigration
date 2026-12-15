using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using System.IO;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:리그커밋]
/// <summary>
/// 리그 통합 — <b>실제 커밋</b>과 <b>같은 입력 재실행(멱등성)</b>. 기존 <see cref="DbToDbRigTests"/> 는 DryRun/Trial(롤백)까지라
/// 커밋 이후에 드러나는 결함(재실행이 같은 행을 또 넣는다 · 새 행의 DELETED=0)을 볼 수 없었다(2026-12-01).
///
/// <para>쓰기를 하므로 세 겹으로 막는다. 하나라도 어긋나면 Skip 이다:</para>
/// <list type="number">
///   <item><description><c>NAIMS_RIG=1</c> 과 <c>NAIMS_RIG_COMMIT=1</c> 을 <b>둘 다</b> 준다.</description></item>
///   <item><description>타겟 서버는 <c>localhost</c> 다(공용 개발 DB·원격 금지).</description></item>
///   <item><description>타겟 DB 이름이 <c>NAIMS2_MigTest_*</c> 또는 <c>NAIMS2_MigVerify_*</c> 다 —
///   <c>NAIMS2_QA</c>(AIATUSW QA)·<c>NAIMS2</c>(개발)·시스템 DB 는 이름으로 막힌다.</description></item>
/// </list>
///
/// 환경변수: <c>NAIMS_TEST_SRC_CONN</c>(소스 ODBC) · <c>NAIMS_TEST_DST_CONN</c>(타겟) — 기존 리그와 같다.
/// 결과 수치는 <see cref="ITestOutputHelper"/> 와 <c>NAIMS_TEST_LOG_DIR</c> 의 로그에 남는다.
/// </summary>
public class DbToDbRigCommitTests
{
    private readonly ITestOutputHelper _out;
    public DbToDbRigCommitTests(ITestOutputHelper output) => _out = output;

    private static string? SrcConn => Environment.GetEnvironmentVariable("NAIMS_TEST_SRC_CONN");
    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");
    private static bool Enabled =>
        Environment.GetEnvironmentVariable("NAIMS_RIG") == "1" &&
        Environment.GetEnvironmentVariable("NAIMS_RIG_COMMIT") == "1";

    private static readonly Regex AllowedDb = new(@"^NAIMS2_(MigTest|MigVerify)_", RegexOptions.IgnoreCase);

    /// <summary>쓰기를 허용할 타겟인가. 아니면 사유를 돌려준다(null 이면 허용).</summary>
    internal static string? RefuseReason(string? dst)
    {
        if (string.IsNullOrWhiteSpace(dst)) return "NAIMS_TEST_DST_CONN 미설정";
        var b = new SqlConnectionStringBuilder(dst);
        var server = b.DataSource.Replace("tcp:", "", StringComparison.OrdinalIgnoreCase).Split(',', '\\')[0].Trim();
        if (!server.Equals("localhost", StringComparison.OrdinalIgnoreCase) && server != "127.0.0.1" && server != ".")
            return $"타겟 서버가 localhost 가 아님({b.DataSource})";
        if (!AllowedDb.IsMatch(b.InitialCatalog))
            return $"타겟 DB 이름이 NAIMS2_MigTest_*/NAIMS2_MigVerify_* 가 아님({b.InitialCatalog})";
        return null;
    }

    [Theory]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_261202;Trusted_Connection=yes;", null)]
    [InlineData("Server=tcp:localhost,1433;Database=NAIMS2_MigVerify_261130;Trusted_Connection=yes;", null)]
    [InlineData("Server=localhost;Database=NAIMS2_QA;Trusted_Connection=yes;", "이름")]
    [InlineData("Server=localhost;Database=NAIMS2;Trusted_Connection=yes;", "이름")]
    [InlineData("Server=localhost;Database=master;Trusted_Connection=yes;", "이름")]
    [InlineData("Server=tcp:192.168.200.205,1433;Database=NAIMS2_MigTest_261202;User Id=x;Password=y;", "localhost")]
    [InlineData("", "미설정")]
    public void Write_guard_allows_only_local_disposable_databases(string dst, string? reasonPart)
    {
        var r = RefuseReason(dst);
        if (reasonPart == null) Assert.Null(r);
        else Assert.Contains(reasonPart, r);
    }

    private static DbToDbOptions Options(RunMode mode) => new()
    {
        SourceKind = DbProviderKind.Oracle,
        SourceMode = DbConnectionMode.Odbc,
        SourceConnStr = SrcConn!,
        TargetConnStr = DstConn!,
        Mode = mode,
        MaxRowsPerTable = 0,
        UseDecryption = true,
        FrameDuplicateDecisions = ReadFrameDecisions(),
    };

    // 실제 사용자가 프로그램에서 저장한 판정만 주입한다. 지정이 없으면 미결이며 승인하지 않는다.
    private static IReadOnlyDictionary<string, FrameDuplicateDecision> ReadFrameDecisions()
    {
        var path = Environment.GetEnvironmentVariable("NAIMS_TEST_FRAME_DECISIONS");
        return string.IsNullOrWhiteSpace(path) ? new Dictionary<string, FrameDuplicateDecision>()
            : JsonSerializer.Deserialize<Dictionary<string, FrameDuplicateDecision>>(File.ReadAllText(path))
              ?? new Dictionary<string, FrameDuplicateDecision>();
    }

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

    /// <summary>
    /// 커밋 → 같은 입력으로 다시 커밋. 두 번째는 <b>적재 0</b> 이어야 한다(멱등).
    /// 2026-12-01 실측으로 이 합격선은 <b>깨져 있다</b>(2회차 +511행: 부모 클래스 NULL 인 TRANSIENT → TR_FRAME 연쇄 등).
    /// 그래서 이 시험은 결함이 고쳐지기 전까지 실패하는 것이 정상이다 — 실패 문구가 어느 표가 늘었는지 알려 준다.
    /// </summary>
    [SkippableFact]
    public async Task Rig_Commit_then_RerunInsertsNothing()
    {
        Skip.IfNot(Enabled, "NAIMS_RIG=1 과 NAIMS_RIG_COMMIT=1 이 둘 다 필요 — 커밋 리그는 opt-in.");
        Skip.If(string.IsNullOrEmpty(SrcConn), "NAIMS_TEST_SRC_CONN 미설정");
        var refuse = RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);

        await CryptoContext.DiscoverOracleCryptoAsync(SrcConn!, DbConnectionMode.Odbc, _ => { });

        long before = await TotalRowsAsync(DstConn!);
        var run1 = await new DbToDbExecutor(Options(RunMode.Commit), _ => { }).RunAsync(CancellationToken.None);
        long afterFirst = await TotalRowsAsync(DstConn!);
        var run2 = await new DbToDbExecutor(Options(RunMode.Commit), _ => { }).RunAsync(CancellationToken.None);
        long afterSecond = await TotalRowsAsync(DstConn!);

        _out.WriteLine($"타겟 행 합계: 이관 전 {before:N0} → 1회차 뒤 {afterFirst:N0} (+{afterFirst - before:N0}) → 2회차 뒤 {afterSecond:N0} (+{afterSecond - afterFirst:N0})");
        _out.WriteLine($"1회차 적재 {run1.TotalInserted} · 재사용 {run1.TotalReused} · 건너뜀 {run1.TotalSkipped} · 오류 {run1.TotalErrors}");
        _out.WriteLine($"2회차 적재 {run2.TotalInserted} · 재사용 {run2.TotalReused} · 건너뜀 {run2.TotalSkipped} · 오류 {run2.TotalErrors}");
        foreach (var t in run2.Tables.Where(t => t.Inserted > 0))
            _out.WriteLine($"  2회차에도 늘어난 표: {t.Summary}");

        Assert.False(run1.DryRun);
        // 보고 수치와 실제 행 증가가 같아야 한다. 산출 자식(스펙트로그램 등)은 TotalInserted 에 들어 있지 않으므로 더해서 본다.
        Assert.Equal(afterFirst - before, run1.TotalInserted + run1.TotalDerivedChildren);
        Assert.True(run2.TotalInserted == 0 && afterSecond == afterFirst,
            $"멱등성 불합격 — 같은 입력 재실행이 {afterSecond - afterFirst}행을 또 넣었다(보고 적재 {run2.TotalInserted}).");
    }
}
