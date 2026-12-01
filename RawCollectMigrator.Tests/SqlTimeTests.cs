using System.Data;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// [찾기:시각정밀도] 시각 파라미터가 <c>datetime2</c> 로 나가는지 못 박는다.
///
/// <para>타입을 비우면 <c>Microsoft.Data.SqlClient</c> 가 <c>DateTime</c> 을
/// <c>SqlDbType.DateTime</c> 으로 추론하고, 그 값은 와이어에서 <b>1/300초로 반올림</b>된다.
/// 타겟 열이 <c>datetime2(7)</c> 여도 그렇다 — 실측(2026-11-30, <c>#temp</c> 왕복):
/// <c>.0010000 → .0000000</c> · <c>.0020000 → .0033333</c> · <c>.1234567 → .1233333</c>.
/// 적재는 성공하고 화면에서만 틀리므로 어떤 게이트에도 걸리지 않는다. 그래서 타입을 시험으로 지킨다.</para>
/// </summary>
public class SqlTimeTests
{
    [Fact]
    public void AddDateTime2_는_타입을_datetime2로_고정한다()
    {
        using var cmd = new SqlCommand();
        var dt = new DateTime(2026, 11, 30, 12, 34, 56).AddTicks(1_234_567);

        var p = SqlTime.AddDateTime2(cmd, "@t", dt);

        Assert.Equal(SqlDbType.DateTime2, p.SqlDbType);
        Assert.Equal(dt, p.Value);          // 100 ns 까지 그대로 — 추론이면 여기서 깎인다
    }

    [Fact]
    public void AddDateTime2_는_null을_DBNull로_넣되_타입을_지킨다()
    {
        using var cmd = new SqlCommand();
        var p = SqlTime.AddDateTime2(cmd, "@t", null);

        Assert.Equal(SqlDbType.DateTime2, p.SqlDbType);
        Assert.Equal(DBNull.Value, p.Value);
    }

    [Fact]
    public void CoerceDateTime2_는_DateTime_파라미터만_고친다()
    {
        using var cmd = new SqlCommand();
        var pDate = cmd.Parameters.AddWithValue("@d", new DateTime(2026, 11, 30));
        var pText = cmd.Parameters.AddWithValue("@s", "2026-11-30");
        var pNull = cmd.Parameters.AddWithValue("@n", DBNull.Value);

        SqlTime.CoerceDateTime2(pDate);
        SqlTime.CoerceDateTime2(pText);
        SqlTime.CoerceDateTime2(pNull);

        Assert.Equal(SqlDbType.DateTime2, pDate.SqlDbType);
        Assert.NotEqual(SqlDbType.DateTime2, pText.SqlDbType);   // 문자열은 건드리지 않는다
        Assert.NotEqual(SqlDbType.DateTime2, pNull.SqlDbType);
    }

    [Fact]
    public void AddWithValue_는_여전히_datetime으로_추론된다()
    {
        // 이 시험은 "왜 SqlTime 이 필요한가" 를 코드로 남긴다. 드라이버가 추론을 바꾸면
        // 이 시험이 먼저 깨져 전제가 달라졌음을 알려 준다.
        using var cmd = new SqlCommand();
        var p = cmd.Parameters.AddWithValue("@t", DateTime.Now);
        Assert.Equal(SqlDbType.DateTime, p.SqlDbType);
    }

    [Theory]
    [InlineData(0L, "2026-11-30T00:00:00.0000000")]
    [InlineData(1L, "2026-11-30T00:00:00.0000010")]          // 1 μs = 10 틱
    [InlineData(36_896_000_000L, "2026-11-30T10:14:56.0000000")]
    [InlineData(86_399_999_999L, "2026-11-30T23:59:59.9999990")]
    public void FromDayOffsetMicros_는_자정_offset을_절대시각으로_되돌린다(long micros, string expect)
    {
        // 기준 시각의 시·분·초는 버리고 날짜만 쓴다.
        var basis = new DateTime(2026, 11, 30, 17, 5, 3);
        Assert.Equal(DateTime.Parse(expect), SqlTime.FromDayOffsetMicros(basis, micros));
    }
}
