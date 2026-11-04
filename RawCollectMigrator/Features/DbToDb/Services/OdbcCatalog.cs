using Microsoft.Win32;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// ════════════════════════════════════════════════════════════════════════════
//  [가이드:ODBC탐색] [GUIDE:ODBC-CATALOG] [찾기:DSN] [찾기:tnsnames]
//  ▣ 이 파일 = "이 PC 가 무엇에 붙을 수 있는가" 의 로컬 근거를 모으는 곳.
//    · Drivers()/DataSources() : 레지스트리에서 ODBC 드라이버·DSN 열거 (32/64 양쪽)
//    · DSN 은 이름만이 아니라 Server/Database/TNS별칭까지 전개한다 — 그래야 접속문자열을 만든다.
//    · TnsCatalog : tnsnames.ora 를 파싱해 "별칭 → HOST/PORT/SERVICE" 를 얻는다.
//      Oracle DSN 의 ServerName 은 TNS 별칭일 뿐이라, 이걸 풀어야 실제 호스트를 안다.
//  ▶ 현장 최빈 사고: 앱은 64비트인데 Oracle ODBC 드라이버가 32비트만 설치 → DSN 이 "안 보임".
//    그래서 양쪽을 다 읽고 UsableHere 로 사용 가능 여부를 구분해 보여준다.
// ════════════════════════════════════════════════════════════════════════════

/// <summary>
/// 이 PC에 설치된 ODBC 드라이버·등록된 DSN 을 Windows 레지스트리에서 읽는다.
/// 접속문자열의 Driver={...} 이름과 DSN 별칭을 사용자가 직접 알 필요 없이 클릭으로 채우게 한다.
///
/// ⚠ 비트수(32/64) 주의: 실제 접속은 프로세스 비트수와 같은 드라이버로만 된다.
///    그러나 "왜 안 보이나"를 진단하려면 반대편도 보여야 하므로 양쪽을 모두 열거하고
///    <see cref="OdbcDsn.UsableHere"/> 로 구분한다.
/// </summary>
public static class OdbcCatalog
{
    /// <summary>현재 프로세스 비트수 라벨(UI 안내용).</summary>
    public static string Bitness => Environment.Is64BitProcess ? "64비트" : "32비트";

    private static readonly (RegistryView View, string Label)[] Views =
    {
        (RegistryView.Registry64, "64비트"),
        (RegistryView.Registry32, "32비트"),
    };

    /// <summary>드라이버 이름으로 DB 종류를 추정한다. 모르면 null.</summary>
    public static DbProviderKind? GuessKindFromDriver(string? driver)
    {
        var d = (driver ?? "").ToLowerInvariant();
        if (d.Length == 0) return null;
        // 드라이버 이름 대신 DLL 경로가 들어오는 DSN 도 있다(예: ...\BIN\SQORA32.DLL).
        if (d.Contains("oracle") || d.Contains("sqora")) return DbProviderKind.Oracle;
        if (d.Contains("sql server") || d.Contains("sqlncli") || d.Contains("msodbcsql"))
            return DbProviderKind.MsSql;
        return null;
    }

    /// <summary>설치된 ODBC 드라이버 목록(32/64 양쪽, 중복 제거).</summary>
    public static IReadOnlyList<OdbcDriver> DriversDetailed()
    {
        var list = new List<OdbcDriver>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (view, label) in Views)
        {
            // 32/64 가 같은 물리 키를 보는 환경에서는 중복이 나므로 이름+비트수로 걸러낸다.
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var k = baseKey.OpenSubKey(@"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers");
                if (k == null) continue;
                foreach (var name in k.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!seen.Add(name + "|" + label)) continue;
                    list.Add(new OdbcDriver(name, label));
                }
            }
            catch { /* 접근 불가 뷰는 건너뛴다 */ }
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>설치된 ODBC 드라이버 이름 목록(이 프로세스에서 쓸 수 있는 것만).</summary>
    public static IReadOnlyList<string> Drivers()
    {
        var list = new List<string>();
        foreach (var d in DriversDetailed())
            if (d.UsableHere) list.Add(d.Name);
        return list;
    }

    /// <summary>등록된 DSN 목록(시스템+사용자 × 64/32비트). 각 DSN 의 Server/Database/TNS별칭까지 전개한다.</summary>
    public static IReadOnlyList<OdbcDsn> DataSources()
    {
        var list = new List<OdbcDsn>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (view, label) in Views)
        {
            Collect(RegistryHive.LocalMachine, "시스템", view, label, list, seen);
            Collect(RegistryHive.CurrentUser, "사용자", view, label, list, seen);
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static void Collect(
        RegistryHive hive, string scope, RegistryView view, string bitness,
        List<OdbcDsn> into, HashSet<string> seen)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var k = baseKey.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\ODBC Data Sources");
            if (k == null) return;
            foreach (var name in k.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!seen.Add($"{name}|{scope}|{bitness}")) continue;

                var driver = Convert.ToString(k.GetValue(name)) ?? "";
                string server = "", database = "", tns = "", uid = "", dbq = "";
                try
                {
                    using var d = baseKey.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\" + name);
                    if (d != null)
                    {
                        // SQL Server 계열: Server / Database.  Oracle 계열: ServerName(=TNS 별칭).
                        server   = Str(d, "Server");
                        database = Str(d, "Database");
                        tns      = Str(d, "ServerName");
                        dbq      = Str(d, "DBQ");          // [찾기:DBQ] Oracle DSN 의 실제 대상
                        uid      = Str(d, "UserID");
                        if (uid.Length == 0) uid = Str(d, "LastUser");
                        // 비밀번호는 의도적으로 읽지 않는다.
                    }
                }
                catch { /* 세부 키 접근 실패는 이름만으로 진행 */ }

                into.Add(new OdbcDsn(name, driver, scope, bitness, server, database, tns, uid, dbq));
            }
        }
        catch { /* 무시 */ }
    }

    private static string Str(RegistryKey k, string name)
    {
        try { return (Convert.ToString(k.GetValue(name)) ?? "").Trim(); }
        catch { return ""; }
    }

    // [찾기:IM002] [찾기:DSN진단]
    /// <summary>
    /// ODBC 접속 실패(특히 IM002 "데이터 원본 이름이 없음") 원인을 이 프로세스 관점에서 진단한다.
    ///
    /// 왜 필요한가: IM002 는 "DSN 이 없다"가 아니라 <b>"이 프로세스가 그 DSN 을 못 본다"</b>는 뜻이다.
    /// 원인이 여러 갈래인데 메시지만으로는 구분이 안 된다.
    ///   · 비트수 불일치      — 64비트 앱인데 DSN/드라이버가 32비트에만 등록됨
    ///   · 권한(사용자) 차이  — 관리자로 실행하면 HKCU 가 관리자 것이라 '사용자 DSN'이 안 보인다
    ///   · 이름 오타·미등록
    /// 그래서 지금 이 프로세스가 실제로 무엇을 보고 있는지를 그대로 찍어 준다.
    /// </summary>
    /// <param name="connStr">실패한 접속문자열(DSN 이름 추출용).</param>
    /// <returns>여러 줄 진단 문자열.</returns>
    public static string DiagnoseDsn(string connStr)
    {
        var wanted = System.Text.RegularExpressions.Regex
            .Match(connStr ?? "", @"(?i)\bDSN\s*=\s*([^;]+)").Groups[1].Value.Trim();

        var sb = new System.Text.StringBuilder();
        sb.Append("[진단] 프로세스 ").Append(Bitness);
        AppendProcessIdentity(sb);

        var all = DataSources();
        DbProviderKind? wantKind = wanted.Length > 0 ? AppendWantedDsn(sb, all, wanted) : null;

        // [찾기:DSN대안] 그냥 전부 나열하면 사람이 고를 수 없다 — 쓸 수 있는 것만, 시스템 DSN 을 앞세워 권한다.
        //   시스템 DSN(HKLM)은 프로세스 권한과 무관하게 보이지만, 사용자 DSN(HKCU)은
        //   관리자 실행 등으로 계정이 바뀌면 사라진 것처럼 보인다 — 그래서 시스템 DSN 이 더 안전하다.
        var usable = all.Where(d => d.UsableHere
                                 && !d.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                                 && d.GuessKind != null
                                 && (wantKind == null || d.GuessKind == wantKind))
                        .OrderByDescending(d => d.Scope == "시스템")
                        .ToList();
        if (usable.Count > 0)
        {
            var best = usable[0];
            sb.Append("\n  · 쓸 수 있는 대안: ")
              .Append(string.Join(", ", usable.Take(5).Select(d => $"{d.Name}[{d.Scope}]")));
            sb.Append("\n  · 바로 고치려면 접속문자열의 DSN 을 '").Append(best.Name).Append("' 로 바꾸세요")
              .Append(best.Scope == "시스템" ? " (시스템 DSN 이라 권한에 관계없이 보입니다)." : ".");
        }
        else
        {
            sb.Append("\n  · 보이는 DSN ").Append(all.Count).Append("개: ")
              .Append(all.Count == 0 ? "(없음)" : string.Join(", ",
                  all.Take(8).Select(d => $"{d.Name}[{d.Scope}·{d.Bitness}]")));
        }

        // [NAIMS-ISSUE:ORACLE-DIRECT-12C] ODBC 는 DSN 등록·드라이버 비트수·프로세스 권한이 모두
        //   맞아야 동작한다. 셋 중 하나만 어긋나도 IM002 로 막히고 원인 구분이 어렵다.
        //   Oracle 은 관리형 드라이버로 그 의존을 통째로 없앨 수 있으므로 그쪽을 먼저 권한다.
        if (wantKind == DbProviderKind.Oracle || wantKind == null)
            sb.Append("\n  · ★ 권장: [다이렉트로 전환] — Oracle 관리형 드라이버는 DSN·클라이언트 설치가 " +
                      "필요 없어 이 문제 자체가 생기지 않습니다(12c 접속 확인됨).");
        sb.Append("\n  · 또는 [DSN 없이 접속] 으로 드라이버를 직접 지정하거나, " +
                  "ODBC 데이터 원본 관리자(" + Bitness + ")에서 DSN 을 등록하세요.");
        return sb.ToString();
    }

    /// <summary>실행 계정과 관리자 여부(관리자로 돌면 사용자 DSN 이 안 보인다).</summary>
    private static void AppendProcessIdentity(System.Text.StringBuilder sb)
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var pr = new System.Security.Principal.WindowsPrincipal(id);
            bool admin = pr.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            sb.Append(" · 사용자 ").Append(id.Name);
            if (admin) sb.Append(" · ⚠ 관리자 권한으로 실행 중 — 이 경우 '사용자 DSN'은 보이지 않습니다");
        }
        catch { }
    }

    /// <summary>찾는 DSN 이 이 프로세스에서 어떻게 보이는지 적는다.</summary>
    /// <returns>그 DSN 의 추정 DB 종류(못 찾으면 null).</returns>
    private static DbProviderKind? AppendWantedDsn(System.Text.StringBuilder sb, IReadOnlyList<OdbcDsn> all, string wanted)
    {
        var hit = all.FirstOrDefault(d => d.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
        sb.Append("\n  · 찾는 DSN: '").Append(wanted).Append("' → ");
        if (hit == null) sb.Append("이 프로세스에서 보이지 않음");
        else if (!hit.UsableHere)
            sb.Append($"{hit.Bitness} 로 등록됨 — 이 앱({Bitness})에서는 쓸 수 없음");
        else sb.Append($"보임 ({hit.Scope}·{hit.Bitness}, {hit.Driver})");
        return hit?.GuessKind;
    }

    // [찾기:다이렉트전환]
    /// <summary>
    /// ODBC 접속문자열(DSN= 또는 DBQ=)을 Oracle 다이렉트(Easy Connect) 형태로 바꾼다.
    /// DSN 의 DBQ(host:port/service)를 그대로 Data Source 로 옮기고 계정·비밀번호를 보존한다.
    /// 대상을 알아낼 수 없으면 빈 문자열을 돌려준다(호출부가 안내).
    /// </summary>
    /// <param name="connStr">ODBC 접속문자열.</param>
    /// <returns>"User Id=..;Password=..;Data Source=host:port/service;" 또는 빈 문자열.</returns>
    public static string ToOracleDirect(string connStr)
    {
        string Val(string key) => System.Text.RegularExpressions.Regex
            .Match(connStr ?? "", $@"(?i)\b{key}\s*=\s*([^;]*)").Groups[1].Value.Trim();

        var target = Val("DBQ");
        if (target.Length == 0)
        {
            var dsnName = Val("DSN");
            if (dsnName.Length > 0)
            {
                var dsn = DataSources().FirstOrDefault(d => d.Name.Equals(dsnName, StringComparison.OrdinalIgnoreCase));
                target = dsn?.Dbq ?? dsn?.TnsAlias ?? "";
            }
        }
        if (target.Length == 0) return "";

        var uid = Val("Uid"); if (uid.Length == 0) uid = Val("User Id");
        var pwd = Val("Pwd"); if (pwd.Length == 0) pwd = Val("Password");
        return $"User Id={uid};Password={pwd};Data Source={target};";
    }

    // [찾기:DSN없이접속]
    /// <summary>
    /// "DSN=이름;Uid=..;Pwd=.." 를 DSN 없이 붙는 형태로 바꾼다.
    /// 레지스트리에서 그 DSN 의 드라이버·대상(DBQ/Server)을 읽어 Driver={...} 형태로 펼친다.
    /// DSN 자체를 못 찾으면 원본을 그대로 돌려준다(호출부가 판단하도록).
    /// </summary>
    /// <param name="connStr">DSN 형식 접속문자열.</param>
    /// <returns>DSN-less 접속문자열. 변환 불가면 원본.</returns>
    public static string ToDsnLess(string connStr)
    {
        var name = System.Text.RegularExpressions.Regex
            .Match(connStr ?? "", @"(?i)\bDSN\s*=\s*([^;]+)").Groups[1].Value.Trim();
        if (name.Length == 0) return connStr ?? "";

        var dsn = DataSources().FirstOrDefault(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (dsn == null) return connStr ?? "";

        // 드라이버 값이 DLL 경로면 드라이버 '이름'으로 바꿔 준다(Driver={이름} 형식이라야 한다).
        var driverName = dsn.Driver;
        if (driverName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var byName = DriversDetailed().FirstOrDefault(d => d.UsableHere && d.GuessKind == dsn.GuessKind);
            if (byName != null) driverName = byName.Name;
        }

        var target = dsn.Dbq.Length > 0 ? $"DBQ={dsn.Dbq};"
                   : dsn.Server.Length > 0 ? $"Server={dsn.Server};" + (dsn.Database.Length > 0 ? $"Database={dsn.Database};" : "")
                   : dsn.TnsAlias.Length > 0 ? $"DBQ={dsn.TnsAlias};" : "";

        // 계정·비밀번호 등 나머지 토큰은 보존한다.
        var kept = (connStr ?? "").Split(';')
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && !t.StartsWith("DSN=", StringComparison.OrdinalIgnoreCase));

        return $"Driver={{{driverName}}};{target}" + string.Join(";", kept) + ";";
    }

    /// <summary>
    /// 기존 접속문자열에서 Driver={...} / DSN=... 토큰만 골라내고 새 토큰을 앞에 붙인다.
    /// 서버·계정 등 나머지 값은 보존한다. (예: Driver 만 바꿔 끼우기)
    /// </summary>
    public static string InjectTarget(string connStr, string newToken)
    {
        var kept = new List<string>();
        foreach (var part in (connStr ?? "").Split(';'))
        {
            var t = part.Trim();
            if (t.Length == 0) continue;
            var key = t.Split('=', 2)[0].Trim();
            if (key.Equals("Driver", StringComparison.OrdinalIgnoreCase)) continue;   // 기존 Driver 제거
            if (key.Equals("DSN", StringComparison.OrdinalIgnoreCase)) continue;       // 기존 DSN 제거
            kept.Add(t);
        }
        var rest = string.Join(";", kept);
        return newToken.TrimEnd(';') + ";" + (rest.Length > 0 ? rest + ";" : "");
    }
}
