using RawCollectMigrator.Features.DbToDb.Services;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>등록된 DSN 한 건(레지스트리 전개 결과 포함).</summary>
/// <param name="Name">DSN 별칭.</param>
/// <param name="Driver">드라이버 표시 이름.</param>
/// <param name="Scope">"시스템" 또는 "사용자".</param>
/// <param name="Bitness">이 DSN 이 등록된 레지스트리 뷰("64비트"/"32비트").</param>
/// <param name="Server">SQL Server 계열 DSN 의 Server 값(없으면 "").</param>
/// <param name="Database">SQL Server 계열 DSN 의 Database 값(없으면 "").</param>
/// <param name="TnsAlias">Oracle 계열 DSN 의 ServerName(=TNS 별칭, 없으면 "").</param>
/// <param name="UserId">DSN 에 저장된 계정(없으면 ""). 비밀번호는 읽지 않는다.</param>
/// <param name="Dbq">
/// Oracle DSN 의 DBQ 값. TNS 별칭일 수도, EZConnect(host:port/service)일 수도 있다.
/// [찾기:DBQ] Oracle ODBC 관리자가 만든 DSN 은 ServerName 이 아니라 여기에 대상을 넣는다 —
/// 이걸 안 읽으면 "DSN 은 보이는데 어디에 붙는지 모르는" 상태가 된다(2026-08-18 실측 반영).
/// </param>
public sealed record OdbcDsn(
    string Name, string Driver, string Scope, string Bitness,
    string Server = "", string Database = "", string TnsAlias = "", string UserId = "",
    string Dbq = "")
{
    /// <summary>이 프로세스 비트수에서 실제로 사용할 수 있는 DSN 인지.</summary>
    public bool UsableHere => Bitness == OdbcCatalog.Bitness;

    /// <summary>드라이버 이름으로 추정한 DB 종류(판정 불가면 null).</summary>
    public DbProviderKind? GuessKind => OdbcCatalog.GuessKindFromDriver(Driver);

    /// <summary>목록 표시용 한 줄 요약.</summary>
    public string Display
    {
        get
        {
            var where = Server.Length > 0
                ? Server + (Database.Length > 0 ? "/" + Database : "")
                : (Dbq.Length > 0 ? Dbq
                   : (TnsAlias.Length > 0 ? "TNS:" + TnsAlias : ""));
            return $"{Name}   [{Scope}·{Bitness}{(UsableHere ? "" : " ✗사용불가")}]   {Driver}"
                 + (where.Length > 0 ? "   → " + where : "");
        }
    }
}
