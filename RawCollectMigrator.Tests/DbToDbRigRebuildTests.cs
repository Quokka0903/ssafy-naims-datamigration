using System.IO;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:리그재구축]
/// <summary>
/// 리그 통합 — <b>빈 타겟에서의 첫 이관</b>(전량 재구축) 후 같은 입력 재실행.
/// 커밋 리그(<see cref="DbToDbRigCommitTests"/>)는 기준본에 61,065행이 이미 있어 INSERT 경로의 2.3% 만 쓴다.
/// 소스 전량을 처음부터 넣는 경로(부모→자식 FK 치환 · blob · 산출 자식 · 시각·enum 변환)는 이 시험으로만 본다.
///
/// <para>타겟의 이관 대상 표를 <b>비우는</b> 시험이라 네 겹으로 막는다. 하나라도 어긋나면 Skip:</para>
/// <list type="number">
///   <item><description><c>NAIMS_RIG=1</c> 과 <c>NAIMS_RIG_REBUILD=1</c> 을 <b>둘 다</b> 준다
///   (커밋 리그의 <c>NAIMS_RIG_COMMIT</c> 와는 따로 — 한쪽을 켠다고 이쪽이 열리지 않는다).</description></item>
///   <item><description>타겟은 localhost 의 <c>NAIMS2_MigTest_*</c>/<c>NAIMS2_MigVerify_*</c> 만
///   (<see cref="DbToDbRigCommitTests.RefuseReason"/> 와 같은 규칙).</description></item>
///   <item><description>실행기 자체의 재구축 방어선(<see cref="DbToDbOptions.RebuildBlockReason"/>: 시스템 DB·원격·DB 이름 재입력)이
///   그대로 켜져 있다.</description></item>
/// </list>
/// 합격선: 재구축 1회차는 <b>적재만</b>(재사용 · 건너뜀 · 오류의 수치는 로그로 남기고 판정은 사람이 한다),
/// 같은 입력 재실행은 <b>적재 0</b>.
/// </summary>
public class DbToDbRigRebuildTests
{
    private readonly ITestOutputHelper _out;
    public DbToDbRigRebuildTests(ITestOutputHelper output) => _out = output;

    private static string? SrcConn => Environment.GetEnvironmentVariable("NAIMS_TEST_SRC_CONN");
    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");
    private static bool Enabled =>
        Environment.GetEnvironmentVariable("NAIMS_RIG") == "1" &&
        Environment.GetEnvironmentVariable("NAIMS_RIG_REBUILD") == "1";

    private static DbToDbOptions Options(bool rebuild) => new()
    {
        SourceKind = DbProviderKind.Oracle,
        SourceMode = DbConnectionMode.Odbc,
        SourceConnStr = SrcConn!,
        TargetConnStr = DstConn!,
        Mode = RunMode.Commit,
        MaxRowsPerTable = 0,
        UseDecryption = true,
        RebuildTargets = rebuild,
        RebuildConfirmDatabase = rebuild ? DbToDbOptions.DatabaseOf(DstConn!) : "",
        FrameDuplicateDecisions = ReadFrameDecisions(),
    };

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

    [Theory]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_261202;Trusted_Connection=yes;", null)]
    [InlineData("Server=localhost;Database=NAIMS2_QA;Trusted_Connection=yes;", "이름")]
    [InlineData("Server=localhost;Database=NAIMS2;Trusted_Connection=yes;", "이름")]
    [InlineData("Server=tcp:192.168.200.205,1433;Database=NAIMS2_MigTest_261202;User Id=x;Password=y;", "localhost")]
    public void The_rebuild_rig_uses_the_same_write_guard_as_the_commit_rig(string dst, string? reasonPart)
    {
        var r = DbToDbRigCommitTests.RefuseReason(dst);
        if (reasonPart == null) Assert.Null(r);
        else Assert.Contains(reasonPart, r);
    }

    [Fact]
    public void The_executors_own_rebuild_guard_refuses_a_wrong_confirmation()
    {
        var o = new DbToDbOptions
        {
            SourceKind = DbProviderKind.Oracle, SourceMode = DbConnectionMode.Odbc, SourceConnStr = "x",
            TargetConnStr = "Server=localhost;Database=NAIMS2_MigTest_261202;Trusted_Connection=yes;",
            RebuildTargets = true, RebuildConfirmDatabase = "NAIMS2_MigTest_other",
        };
        Assert.NotNull(o.RebuildBlockReason());
    }

    /// <summary>
    /// 이관 대상 표(와 산출 자식표)를 <b>참조하는 계획 밖의 표</b>(직접·간접)를 먼저 비운다.
    /// 재구축은 이 표들이 행을 붙들고 있으면 FK 위반으로 멈추도록 만들어져 있다(옳은 방어선) — 그래서 기준본(운영 사본)처럼
    /// 다른 트랙의 표가 차 있는 DB 에서는 그대로는 시작할 수 없다. 현장의 「빈 타겟」은 이 표들도 비어 있으므로 같은 상태로 맞춘다.
    /// 코드표·시드 행(이관 대상을 참조하지 않는 표)은 건드리지 않는다 — 현장에도 있는 것이다.
    /// 쓰기 가드(<see cref="DbToDbRigCommitTests.RefuseReason"/>)를 통과한 1회용 시험 DB 에서만 호출한다.
    /// </summary>
    private static async Task<List<(string Table, int Rows)>> ClearPlanDependentsAsync(string conn)
    {
        var plan = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in MigrationPlan.Defaults())
        {
            plan.Add(p.TargetTable);
            if (p.DerivedChild is { } dc) plan.Add(dc.TargetTable);
        }

        await using var cn = new SqlConnection(conn);
        await cn.OpenAsync();

        var edges = new List<(string Child, string Parent)>();
        await using (var q = cn.CreateCommand())
        {
            q.CommandText = "SELECT OBJECT_NAME(parent_object_id), OBJECT_NAME(referenced_object_id) FROM sys.foreign_keys";
            await using var r = await q.ExecuteReaderAsync();
            while (await r.ReadAsync()) edges.Add((r.GetString(0), r.GetString(1)));
        }

        // 계획 표를 (직접·간접) 참조하는 표 = 계획 표에서 자식 방향으로 닫힌 집합
        var dependents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var frontier = new Queue<string>(plan);
        while (frontier.Count > 0)
        {
            var parent = frontier.Dequeue();
            foreach (var (child, par) in edges)
                if (par.Equals(parent, StringComparison.OrdinalIgnoreCase) && !plan.Contains(child) && dependents.Add(child))
                    frontier.Enqueue(child);
        }

        // 자식이 먼저 지워지도록 여러 번 시도한다(FK 위반 = 아직 자식이 남아 있음). 진척이 없으면 멈춘다.
        var cleared = new List<(string, int)>();
        var remaining = new HashSet<string>(dependents, StringComparer.OrdinalIgnoreCase);
        while (remaining.Count > 0)
        {
            int progress = 0;
            foreach (var t in remaining.ToList())
            {
                await using var cmd = cn.CreateCommand();
                cmd.CommandText = $"DELETE FROM [{t}]";
                cmd.CommandTimeout = 300;
                try { var n = await cmd.ExecuteNonQueryAsync(); cleared.Add((t, n)); remaining.Remove(t); progress++; }
                catch (SqlException ex) when (ex.Number == 547) { /* 아직 이 표를 참조하는 자식이 남음 */ }
            }
            if (progress == 0)
                throw new InvalidOperationException("이관 대상을 참조하는 표를 비우지 못했다: " + string.Join(", ", remaining));
        }
        return cleared;
    }

    private static readonly (string Table, string Column)[] NameColumns =
    {
        ("STD_CLASSES", "CLASS_NAME"), ("STD_VESSEL_DATA", "VESSEL_NAME"), ("STD_ACTV_SONAR", "SONAR_NAME"), ("STD_TRANSIENT", "TR_NAME"),
    };

    /// <summary>이름 컬럼 4곳의 (표, 이름이 있는 행 수, 판독 불가 행 수). 값은 기록하지 않는다.</summary>
    private static async Task<List<(string Table, int Total, int Bad)>> UnreadableNamesAsync(string conn)
    {
        var result = new List<(string, int, int)>();
        await using var cn = new SqlConnection(conn);
        await cn.OpenAsync();
        foreach (var (table, column) in NameColumns)
        {
            await using var cmd = cn.CreateCommand();
            cmd.CommandText = $"SELECT [{column}] FROM [{table}] WHERE [{column}] IS NOT NULL";
            cmd.CommandTimeout = 120;
            await using var r = await cmd.ExecuteReaderAsync();
            int total = 0, bad = 0;
            while (await r.ReadAsync())
            {
                total++;
                if (!MigrationSession.IsReadable(Convert.ToString(r.GetValue(0)))) bad++;
            }
            result.Add((table, total, bad));
        }
        return result;
    }

    /// <summary>전량 재구축으로 빈 상태에서 첫 이관 → 같은 입력 재실행(멱등 보충). 두 번째는 적재 0 이어야 한다.</summary>
    [SkippableFact]
    public async Task Rig_Rebuild_then_RerunInsertsNothing()
    {
        Skip.IfNot(Enabled, "NAIMS_RIG=1 과 NAIMS_RIG_REBUILD=1 이 둘 다 필요 — 재구축 리그는 opt-in.");
        Skip.If(string.IsNullOrEmpty(SrcConn), "NAIMS_TEST_SRC_CONN 미설정");
        var refuse = DbToDbRigCommitTests.RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);

        await CryptoContext.DiscoverOracleCryptoAsync(SrcConn!, DbConnectionMode.Odbc, _ => { });

        var cleared = await ClearPlanDependentsAsync(DstConn!);
        foreach (var (table, rows) in cleared.Where(c => c.Rows > 0))
            _out.WriteLine($"  사전 정리(이관 대상을 참조하는 계획 밖 표): {table} {rows:N0}행 삭제");

        long before = await TotalRowsAsync(DstConn!);
        var run1 = await new DbToDbExecutor(Options(rebuild: true), _ => { }).RunAsync(CancellationToken.None);
        long afterFirst = await TotalRowsAsync(DstConn!);
        var run2 = await new DbToDbExecutor(Options(rebuild: false), _ => { }).RunAsync(CancellationToken.None);
        long afterSecond = await TotalRowsAsync(DstConn!);

        _out.WriteLine($"타겟 행 합계: 재구축 전 {before:N0} → 1회차(재구축) 뒤 {afterFirst:N0} → 2회차(멱등) 뒤 {afterSecond:N0} (+{afterSecond - afterFirst:N0})");
        _out.WriteLine($"1회차(재구축) 적재 {run1.TotalInserted} · 재사용 {run1.TotalReused} · 건너뜀 {run1.TotalSkipped} · 오류 {run1.TotalErrors}");
        _out.WriteLine($"2회차(멱등)   적재 {run2.TotalInserted} · 재사용 {run2.TotalReused} · 건너뜀 {run2.TotalSkipped} · 오류 {run2.TotalErrors}");
        foreach (var t in run1.Tables.Where(t => t.Skipped > 0 || t.Errors.Count > 0))
            _out.WriteLine($"  1회차 건너뜀·오류 표: {t.Summary}");
        foreach (var t in run1.Tables.Where(t => t.Reused > 0))
            _out.WriteLine($"  1회차에 재사용(빈 타겟인데 재사용 = 소스 안의 중복 키): {t.Source} {t.Reused}");
        foreach (var t in run2.Tables.Where(t => t.Inserted > 0))
            _out.WriteLine($"  2회차에도 늘어난 표: {t.Summary}");

        // 방금 INSERT 한 행을 2회차가 복합키로 재사용하면서 소스와 값을 비교한다(ConflictHandler) — 여기서 다른 값이 나오면
        // 「INSERT 경로가 넣은 값」과 「소스에서 오는 값」이 어긋난다는 뜻이다(값은 기록하지 않고 컬럼명·건수만).
        var conflicted = run2.Tables.Where(t => t.Conflicts.Count > 0).ToList();
        foreach (var t in conflicted)
        {
            var cols = t.Conflicts.SelectMany(c => c.Diffs).GroupBy(d => d.Column, StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Key}×{g.Count()}");
            _out.WriteLine($"  2회차 충돌 {t.Source}: {t.Conflicts.Count}행 · 다른 컬럼 {string.Join(", ", cols)}");
        }

        // 빈 타겟에서는 이름 컬럼이 전부 이번 이관이 복호화해 넣은 값이다 — 판독 불가가 하나라도 있으면 복호화 결함이다.
        // (커밋 리그·세션 리그는 이름 행이 이미 있어 재사용만 하므로 이 경로를 보지 못한다.)
        var unreadable = await UnreadableNamesAsync(DstConn!);
        foreach (var (table, total, bad) in unreadable)
            _out.WriteLine($"  이름 판독 {table}: {total - bad}/{total}");

        Assert.False(run1.DryRun);
        Assert.True(run1.TotalInserted > 0, "재구축 1회차가 아무것도 적재하지 못했다.");
        Assert.True(conflicted.Count == 0,
            $"방금 넣은 행을 2회차가 비교했더니 소스와 값이 다르다 — INSERT 경로와 비교 경로가 어긋난다: {string.Join(", ", conflicted.Select(t => $"{t.Source}×{t.Conflicts.Count}"))}");
        Assert.All(unreadable, u => Assert.True(u.Bad == 0, $"{u.Table}: 이름 {u.Bad}/{u.Total} 판독 불가 — 복호화 결함 의심"));
        Assert.True(run2.TotalInserted == 0 && afterSecond == afterFirst,
            $"멱등성 불합격 — 재구축 뒤 같은 입력 재실행이 {afterSecond - afterFirst}행을 또 넣었다(보고 적재 {run2.TotalInserted}).");
    }
}
