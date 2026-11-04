using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.Startup.Services;

/// <summary>접속 문자열로 실제 접속해 버전 SQL 을 읽어 본다. 실패 사유는 예외 대신 문자열로 돌려준다.</summary>
public static class ConnectionTester
{
    // [찾기:DSN자동폴백]
    /// <summary>
    /// 지정 DB에 접속해 버전 SQL 을 실행한다. 실패 사유는 문자열로 돌려준다.
    ///
    /// ODBC 에서 IM002(데이터 원본 이름 없음)가 나면 <b>DSN-less 로 한 번 자동 재시도</b>한다.
    /// 이 PC 처럼 ODBC 등록이 어긋나 있으면(목록에는 있는데 서브키가 고아이거나 그 반대)
    /// DSN 이름 해석만 실패하고 드라이버 자체는 멀쩡한 경우가 있다 — 그때 DSN 을 빼고
    /// 드라이버·대상을 직접 지정하면 그대로 붙는다. 현장에서 이 한 번의 재시도가
    /// 이관 전체를 멈추게 두지 않는다.
    /// </summary>
    /// <returns>성공 여부, 표시 메시지, 실제로 접속에 성공한 문자열(폴백됐으면 바뀐 값).</returns>
    public static async Task<(bool ok, string msg, string workingConn)> TestWithFallbackAsync(
        DbProviderKind kind, DbConnectionMode mode, string conn)
    {
        var (ok, msg) = await TestAsync(kind, mode, conn);
        if (ok || mode != DbConnectionMode.Odbc || !msg.Contains("IM002"))
            return (ok, msg, conn);

        var dsnLess = OdbcCatalog.ToDsnLess(conn);
        if (dsnLess == conn || dsnLess.Length == 0) return (ok, msg, conn);

        var (ok2, msg2) = await TestAsync(kind, mode, dsnLess);
        if (!ok2) return (false, msg + "\n[자동 폴백] DSN 없이도 시도했으나 실패 — " + msg2, conn);

        return (true,
            msg2 + "\n[자동 폴백] DSN 이름 해석이 실패해 DSN 없이 붙었습니다 " +
                   "(드라이버·대상 직접 지정). 접속문자열을 이 값으로 바꿨습니다.",
            dsnLess);
    }

    /// <summary>지정 DB에 접속해 버전 SQL 을 실행한다. 실패 사유는 문자열로 돌려준다.</summary>
    public static async Task<(bool ok, string msg)> TestAsync(
        DbProviderKind kind, DbConnectionMode mode, string conn)
    {
        if (string.IsNullOrWhiteSpace(conn)) return (false, "접속 문자열이 비어 있습니다.");
        try
        {
            await using var cn = DbProvider.CreateConnection(kind, mode, conn);
            await cn.OpenAsync();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = DbProvider.VersionSql(kind);
            var v = Convert.ToString(await cmd.ExecuteScalarAsync()) ?? "";
            var line = v.Split('\n')[0].Trim();
            return (true, $"{AppSession.ServerOf(conn)} — {(line.Length > 120 ? line[..120] + "…" : line)}");
        }
        catch (Exception ex)
        {
            var msg = ExceptionText.Describe(ex);
            // [찾기:접속계측] 화면 값과 실제 전달값이 다를 수 있으므로 시도 내용을 먼저 박아 둔다.
            msg += "\n" + DbProvider.DescribeAttempt(kind, mode, conn);
            // [찾기:IM002] ODBC 실패는 메시지만으로 원인을 못 가린다 — 이 프로세스가 본 것을 함께 보여준다.
            if (mode == DbConnectionMode.Odbc || msg.Contains("IM00"))
                msg += "\n" + OdbcCatalog.DiagnoseDsn(conn);
            return (false, msg);
        }
    }
}
