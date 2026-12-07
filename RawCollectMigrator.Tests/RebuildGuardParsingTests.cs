using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 전량 재구축 보호(<see cref="DbToDbOptions.RebuildBlockReason"/>)가 서버·DB 이름을 읽는 방식과 SqlClient 가 실제로 접속하는 곳의 일치.
/// 보호 함수는 접속문자열을 ';' 로 쪼개 <b>첫</b> 키를 읽지만 SqlClient 는 같은 키가 또 나오면 <b>마지막</b> 값을 쓴다 —
/// <c>Server=localhost;Server=prodsrv</c> 면 보호는 「로컬」로 보고 실제로는 prodsrv 에 접속한다(2026-12-06 실측).
/// 2026-12-06 사용자 승인(D4)으로 보호가 접속문자열을 SqlClient 와 같은 방식으로 읽는다 — 이 시험이 그 일치를 고정한다.
/// </summary>
public sealed class RebuildGuardParsingTests
{
    [Theory]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;")]
    [InlineData("Data Source=tcp:127.0.0.1,1433;Initial Catalog=NAIMS2_MigTest_X;Integrated Security=true;")]
    [InlineData("Server=prodsrv;Database=NAIMS2;User Id=u;Password=p;")]
    public void For_ordinary_strings_the_guard_and_sqlclient_read_the_same_database(string conn)
    {
        Assert.Equal(new SqlConnectionStringBuilder(conn).InitialCatalog, DbToDbOptions.DatabaseOf(conn));
    }

    [Theory]
    [InlineData("Server=localhost;Server=prodsrv;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;")]
    [InlineData("Server=localhost;Data Source=prodsrv;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;")]
    public void A_duplicated_server_key_must_not_make_a_remote_target_look_local(string conn)
    {
        var effective = new SqlConnectionStringBuilder(conn).DataSource;
        Assert.Equal(DbToDbOptions.IsLocalServer($"Server={effective};"), DbToDbOptions.IsLocalServer(conn));
    }

    [Theory]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_X;Database=NAIMS2;Trusted_Connection=yes;")]
    public void A_duplicated_database_key_must_name_the_database_sqlclient_really_uses(string conn)
    {
        Assert.Equal(new SqlConnectionStringBuilder(conn).InitialCatalog, DbToDbOptions.DatabaseOf(conn));
    }

    private static DbToDbOptions Rebuild(string conn, string confirm) => new()
    {
        RebuildTargets = true, TargetConnStr = conn, RebuildConfirmDatabase = confirm,
    };

    [Fact]
    public void The_full_guard_refuses_a_duplicated_server_key_that_really_points_at_a_remote_host()
    {
        var why = Rebuild("Server=localhost;Server=prodsrv;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;", "NAIMS2_MigTest_X")
            .RebuildBlockReason();
        Assert.NotNull(why);
        Assert.Contains("prodsrv", why);
    }

    [Fact]
    public void The_full_guard_asks_for_the_database_sqlclient_really_uses()
    {
        const string Conn = "Server=localhost;Database=NAIMS2_MigTest_X;Database=NAIMS2;Trusted_Connection=yes;";
        Assert.NotNull(Rebuild(Conn, "NAIMS2_MigTest_X").RebuildBlockReason());   // 실제 대상은 NAIMS2 — 앞 이름으로는 통과 못 함
        Assert.Null(Rebuild(Conn, "NAIMS2").RebuildBlockReason());                  // 실제 대상 이름을 쳤을 때만(로컬이므로) 통과
    }

    [Theory]
    [InlineData("Driver={ODBC Driver 17 for SQL Server};Server=localhost;Database=NAIMS2_MigTest_X;")]
    [InlineData("Server=localhost;Bogus=1;Database=NAIMS2_MigTest_X;")]
    public void A_string_sqlclient_cannot_read_never_passes_the_rebuild_guard(string conn)
    {
        var why = Rebuild(conn, "NAIMS2_MigTest_X").RebuildBlockReason();
        Assert.NotNull(why);
        Assert.Contains("SqlClient", why);
    }

    [Fact]
    public void An_ordinary_local_target_with_the_right_confirmation_still_passes()
    {
        Assert.Null(Rebuild("Server=localhost;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;", "NAIMS2_MigTest_X").RebuildBlockReason());
    }

    [Fact]
    public void A_non_sqlclient_display_string_still_yields_its_database_name()
    {
        Assert.Equal("NAIMS2_MigTest_X",
            DbToDbOptions.DatabaseOf("Driver={ODBC Driver 17 for SQL Server};Server=localhost;Database=NAIMS2_MigTest_X;"));
    }
}
