using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 전량 재구축 보호(<see cref="DbToDbOptions.RebuildBlockReason"/>)가 서버·DB 이름을 읽는 방식과 SqlClient 가 실제로 접속하는 곳의 일치.
/// 보호 함수는 접속문자열을 ';' 로 쪼개 <b>첫</b> 키를 읽지만 SqlClient 는 같은 키가 또 나오면 <b>마지막</b> 값을 쓴다 —
/// <c>Server=localhost;Server=prodsrv</c> 면 보호는 「로컬」로 보고 실제로는 prodsrv 에 접속한다(2026-12-06 실측).
/// 보호 로직은 손대지 않기로 한 영역이라(NEEDS_DECISION D4) 알려진 불일치는 <b>건너뜀</b> 시험으로 남겨 두었고,
/// 정상 문자열에서 두 해석이 같은지는 지금도 고정한다.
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

    [Theory(Skip = "알려진 불일치 — 중복 키는 보호가 첫 값, SqlClient 가 마지막 값을 쓴다. NEEDS_DECISION D4 승인 시 활성화")]
    [InlineData("Server=localhost;Server=prodsrv;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;")]
    [InlineData("Server=localhost;Data Source=prodsrv;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;")]
    public void A_duplicated_server_key_must_not_make_a_remote_target_look_local(string conn)
    {
        var effective = new SqlConnectionStringBuilder(conn).DataSource;
        Assert.Equal(DbToDbOptions.IsLocalServer($"Server={effective};"), DbToDbOptions.IsLocalServer(conn));
    }

    [Theory(Skip = "알려진 불일치 — NEEDS_DECISION D4 승인 시 활성화")]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_X;Database=NAIMS2;Trusted_Connection=yes;")]
    public void A_duplicated_database_key_must_name_the_database_sqlclient_really_uses(string conn)
    {
        Assert.Equal(new SqlConnectionStringBuilder(conn).InitialCatalog, DbToDbOptions.DatabaseOf(conn));
    }
}
