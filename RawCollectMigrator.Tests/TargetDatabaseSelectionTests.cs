using RawCollectMigrator.Features.DbToDb.Models;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// [찾기:DB선택] [찾기:타겟판정] 2026-12-01 사고의 재발 방지.
/// 연결 탐색 창에서 서버만 고르면 타겟이 <c>Database=master</c> 가 됐고, 세대 프로브 0/4 를 "구세대" 로 읽어
/// G1 이 통과했다 — 매핑은 22개 표 전부 "타겟 스키마 없음" 이었다.
/// </summary>
public class TargetDatabaseSelectionTests
{
    // ── 판정 규칙 ────────────────────────────────────────────────

    [Theory]
    [InlineData("master")]
    [InlineData("MSDB")]
    [InlineData("model")]
    [InlineData("tempdb")]
    public void System_databases_are_never_targets_even_if_they_had_tables(string name)
    {
        var kind = TargetDatabaseInfo.Classify(name, probeTablesPresent: 4, probeColumnsPresent: 4, probeCount: 4);
        Assert.Equal(TargetDatabaseKind.System, kind);
    }

    [Fact]
    public void No_probe_tables_means_not_naims2_not_legacy()
    {
        // 사고의 핵심: 표가 없어서 열도 없는 것을 "묶음 미적용(구세대)" 로 읽으면 안 된다.
        var kind = TargetDatabaseInfo.Classify("SomeOtherDb", probeTablesPresent: 0, probeColumnsPresent: 0, probeCount: 4);
        Assert.Equal(TargetDatabaseKind.NotNaims2, kind);
    }

    [Theory]
    [InlineData(4, 4, TargetDatabaseKind.Final1)]
    [InlineData(4, 0, TargetDatabaseKind.Legacy0)]
    [InlineData(4, 2, TargetDatabaseKind.Mixed)]
    [InlineData(1, 0, TargetDatabaseKind.Legacy0)]   // 부분 시뮬 DB — 표가 일부만 있어도 NAIMS2 다
    public void Naims2_databases_are_classified_by_generation(int tables, int columns, TargetDatabaseKind expected)
    {
        Assert.Equal(expected, TargetDatabaseInfo.Classify("NAIMS2_X", tables, columns, 4));
    }

    [Fact]
    public void Foreign_naims2_database_from_rules_is_blocked_with_its_reason()
    {
        // NAIMS2_QA 는 AIATUSW QA 고정 자료 DB 다 — 표 모양은 우리 시험 DB 와 같아서 이름으로만 가른다.
        Assert.Equal(TargetDatabaseKind.Foreign, TargetDatabaseInfo.Classify("naims2_qa", 4, 4, 4));
        Assert.Contains("AIATUSW", TargetDatabaseInfo.ForeignReason("NAIMS2_QA"));
        Assert.Null(TargetDatabaseInfo.ForeignReason("NAIMS2_DBMig_Test"));
    }

    [Theory]
    [InlineData(TargetDatabaseKind.Foreign, false)]
    [InlineData(TargetDatabaseKind.Final1, true)]
    [InlineData(TargetDatabaseKind.Legacy0, true)]
    [InlineData(TargetDatabaseKind.Mixed, false)]
    [InlineData(TargetDatabaseKind.NotNaims2, false)]
    [InlineData(TargetDatabaseKind.System, false)]
    public void Only_a_single_generation_naims2_database_can_be_picked(TargetDatabaseKind kind, bool usable)
    {
        Assert.Equal(usable, new TargetDatabaseInfo("d", kind, 0, 0, 4, 0).CanUseAsTarget);
    }

    [Fact]
    public void Unreadable_database_shows_its_reason_not_not_naims2()
    {
        var d = new TargetDatabaseInfo("Locked", TargetDatabaseKind.Unreadable, 0, 0, 0, 0, "The server principal is not able to access the database");
        Assert.False(d.CanUseAsTarget);
        Assert.StartsWith("읽지 못함", d.Verdict);
        Assert.Contains("not able to access", d.Verdict);
        Assert.DoesNotContain("NAIMS2 아님", d.Verdict);
    }

    [Fact]
    public void Structure_warning_is_shown_but_does_not_block_picking()
    {
        var d = new TargetDatabaseInfo("Lite", TargetDatabaseKind.Final1, 4, 4, 4, 30, "FILESTREAM 열 0개");
        Assert.True(d.CanUseAsTarget);
        Assert.Contains("FILESTREAM 열 0개", d.Verdict);
        Assert.DoesNotContain("⚠", new TargetDatabaseInfo("Ok", TargetDatabaseKind.Final1, 4, 4, 4, 30).Verdict);
    }

    // ── 접속문자열 ────────────────────────────────────────────────

    private static DbEndpoint Local => new() { Kind = DbProviderKind.MsSql, Host = "localhost", Port = 1433 };

    [Fact]
    public void Server_only_connection_string_never_names_master()
    {
        var direct = Local.BuildConnectionString(DbConnectionMode.Direct, integrated: true);
        var odbc = Local.BuildConnectionString(DbConnectionMode.Odbc, integrated: true);

        Assert.DoesNotContain("master", direct, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Database=", direct, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("master", odbc, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Picked_database_goes_into_the_connection_string()
    {
        var direct = Local.BuildConnectionString(DbConnectionMode.Direct, integrated: true, database: "NAIMS2_DBMig_Test");
        var odbc = Local.BuildConnectionString(DbConnectionMode.Odbc, integrated: true, database: "NAIMS2_DBMig_Test");

        Assert.Equal("NAIMS2_DBMig_Test", DbToDbOptions.DatabaseOf(direct));
        Assert.Equal("NAIMS2_DBMig_Test", DbToDbOptions.DatabaseOf(odbc));
    }
}
