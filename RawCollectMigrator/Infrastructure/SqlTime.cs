using System.Data;
using Microsoft.Data.SqlClient;

namespace RawCollectMigrator.Infrastructure;

// [찾기:시각정밀도] [NAIMS-ISSUE:DATETIME2-PRECISION]
/// <summary>
/// 시각을 타겟 DB 로 넘기는 단일 통로. <b>datetime2(7) 로 명시해서</b> 넘긴다.
///
/// <para><b>왜 필요한가 (2026-11-30 실측).</b> <c>AddWithValue(DateTime)</c> 처럼 타입을 비워 두면
/// <c>Microsoft.Data.SqlClient</c> 가 <c>SqlDbType.DateTime</c> 으로 추론하고, 그 값은 와이어에서
/// <b>1/300초 격자로 반올림</b>된다. 타겟 열이 <c>datetime2(7)</c> 여도 그렇다 — 서버가 받기 전에
/// 이미 깎여 있다. 실측(<c>#temp (v datetime2(7))</c> 왕복):</para>
/// <list type="table">
///   <item><description>넣은 값 <c>12:34:56.0010000</c> → 추론 <c>.0000000</c> · 명시 <c>.0010000</c></description></item>
///   <item><description>넣은 값 <c>12:34:56.0020000</c> → 추론 <c>.0033333</c> · 명시 <c>.0020000</c></description></item>
///   <item><description>넣은 값 <c>12:26:40.1234567</c> → 추론 <c>.1233333</c> · 명시 <c>.1234567</c></description></item>
/// </list>
/// <para>밀리초조차 보존되지 않는다. NAIMS2 는 100 ns 를 시각의 정본 단위로 쓰므로
/// (열 232개가 전부 <c>datetime2(7)</c> — 11-30 실측), 우리가 넣은 행만 3.33 ms 격자에 놓이면
/// 그 자체가 이관 행의 지문이 된다. 멱등 대조(<c>WHERE &lt;시각열&gt; = @p</c>)도 같은 경로를 타므로
/// 클라이언트가 7자리로 쓴 행과는 영원히 못 맞춘다.</para>
///
/// <para><b>타겟에 구 <c>datetime</c> 열은 없다</b>(11-30 실측: <c>datetime2</c> 232 · <c>date</c> 1 ·
/// <c>datetime</c> 0). 그래서 "<c>DateTime</c> 값이면 <c>DateTime2</c>" 로 일괄 적용해도 안전하다.
/// <c>date</c> 열은 서버가 datetime2 → date 로 받아 준다.</para>
///
/// <para>소스(레거시 MsSQL·Oracle) 조회 파라미터에는 쓰지 않는다 — 그쪽은 타입 규약이 다르다.</para>
/// </summary>
public static class SqlTime
{
    /// <summary>1 마이크로초 = 10 틱(100 ns).</summary>
    public const long TicksPerMicrosecond = 10L;

    /// <summary>
    /// <paramref name="cmd"/> 에 <c>datetime2(7)</c> 파라미터를 더한다.
    /// <paramref name="value"/> 가 null 이면 <see cref="DBNull"/> 로 넣는다(타입은 그대로 유지).
    /// </summary>
    public static SqlParameter AddDateTime2(SqlCommand cmd, string name, DateTime? value)
    {
        var p = cmd.Parameters.Add(name, SqlDbType.DateTime2);
        p.Value = value.HasValue ? value.Value : (object)DBNull.Value;
        return p;
    }

    /// <summary>
    /// 이미 만든 파라미터의 값이 <see cref="DateTime"/> 이면 타입을 <c>datetime2</c> 로 고친다.
    /// 값으로만 타입이 정해지는 일반 경로(열 목록을 실행 시 조립하는 INSERT·대조 SELECT)용이다.
    /// </summary>
    public static void CoerceDateTime2(SqlParameter p)
    {
        if (p.Value is DateTime) p.SqlDbType = SqlDbType.DateTime2;
    }

    /// <summary>
    /// 자정 기준 offset μs 를 절대 시각으로 되돌린다.
    /// 옛 <c>*_MICROSEC</c> 열(자정 offset)이 <c>*_DATETIME</c>(절대 벽시계)으로 바뀌어 필요해졌다.
    /// </summary>
    /// <param name="dateBasis">날짜를 가져올 기준 시각(시·분·초는 버린다).</param>
    /// <param name="dayOffsetMicros">자정 이후 마이크로초.</param>
    public static DateTime FromDayOffsetMicros(DateTime dateBasis, long dayOffsetMicros)
        => dateBasis.Date.AddTicks(dayOffsetMicros * TicksPerMicrosecond);
}
