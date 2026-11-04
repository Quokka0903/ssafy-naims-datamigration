using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>이 PC 에서 찾기: ODBC · TNS 카탈로그, 로컬 Oracle · SQL Server 서비스.</summary>
public static partial class EndpointDiscovery
{
    // ════════════════════════════════════════════════════════════════
    //  A층 — 로컬 카탈로그 (부작용 0)
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// 이 PC의 ODBC DSN 과 tnsnames.ora 를 합쳐 접속 후보를 만든다.
    /// Oracle DSN 의 TNS 별칭은 tnsnames 항목과 대조해 실제 호스트/포트/서비스로 전개한다.
    /// 네트워크를 전혀 건드리지 않는다.
    /// </summary>
    public static List<DbEndpoint> FromLocalCatalog()
    {
        // 설치돼 있으나 꺼져 있는 로컬 Oracle 도 후보에 올린다(없다고 오해하지 않게).
        var list = FromLocalOracleServices();
        list.AddRange(FromLocalSqlServerServices());   // [찾기:로컬MSSQL]
        var tns = TnsCatalog.ReadAll();
        var tnsByAlias = new Dictionary<string, TnsEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tns) tnsByAlias[t.Alias] = t;

        // ① 등록된 DSN
        foreach (var d in OdbcCatalog.DataSources())
        {
            var kind = d.GuessKind;
            if (kind == null) continue;   // DB 계열이 아닌 DSN(엑셀·텍스트 등)은 제외

            string host = "", instance = "";
            int port = 0;

            if (kind == DbProviderKind.Oracle)
            {
                // [찾기:DBQ] Oracle DSN 의 대상은 두 형태다.
                //   ① ServerName / DBQ 가 TNS 별칭  → tnsnames 로 전개
                //   ② DBQ 가 EZConnect(host:port/service) → 그 자체가 접속 대상
                var target = d.TnsAlias.Length > 0 ? d.TnsAlias : d.Dbq;

                if (TryParseEzConnect(target, out var eh, out var ep, out var es))
                {
                    host = eh; port = ep; instance = es;
                }
                else if (target.Length > 0 && tnsByAlias.TryGetValue(target, out var e))
                {
                    host = e.Host; port = e.Port; instance = e.Service;
                }
                else instance = target;
            }
            else
            {
                // Server 값은 "호스트,포트" 또는 "호스트\인스턴스" 형태일 수 있다.
                (host, port, instance) = SplitSqlServerTarget(d.Server);
            }

            list.Add(new DbEndpoint
            {
                Kind = kind.Value,
                Host = host,
                Port = port,
                Instance = instance,
                Dsn = d.Name,
                Origin = "ODBC-DSN",
                Detail = d.UsableHere
                    ? $"{d.Scope}·{d.Bitness} · {d.Driver}"
                    : $"⚠ {d.Bitness} DSN — 이 앱({OdbcCatalog.Bitness})에서는 사용 불가 · {d.Driver}",
            });
        }

        // ② tnsnames 항목 중 DSN 으로 안 잡힌 것
        var haveTns = new HashSet<string>(
            list.Where(x => x.Kind == DbProviderKind.Oracle && x.Host.Length > 0)
                .Select(x => $"{x.Host}:{x.Port}/{x.Instance}"),
            StringComparer.OrdinalIgnoreCase);

        foreach (var t in tns)
        {
            var key = $"{t.Host}:{t.Port}/{t.Service}";
            if (!haveTns.Add(key)) continue;
            list.Add(new DbEndpoint
            {
                Kind = DbProviderKind.Oracle,
                Host = t.Host,
                Port = t.Port,
                Instance = t.Service,
                Origin = "tnsnames",
                Detail = $"별칭 {t.Alias} · {System.IO.Path.GetFileName(t.SourceFile)}",
            });
        }

        return list;
    }

    /// <summary>
    /// EZConnect 문자열 "host:port/service" (포트 생략 가능: "host/service")를 분해한다.
    /// Oracle ODBC 관리자가 만든 DSN 의 DBQ 가 이 형태인 경우가 많다.
    /// </summary>
    /// <returns>형태가 맞으면 true.</returns>
    public static bool TryParseEzConnect(string? s, out string host, out int port, out string service)
    {
        host = ""; port = 0; service = "";
        var t = (s ?? "").Trim();
        if (t.Length == 0) return false;

        int slash = t.IndexOf('/');
        if (slash <= 0 || slash == t.Length - 1) return false;   // 서비스명이 있어야 EZConnect 다

        var left = t[..slash];
        service = t[(slash + 1)..].Trim();

        int colon = left.IndexOf(':');
        if (colon > 0)
        {
            host = left[..colon].Trim();
            if (!int.TryParse(left[(colon + 1)..].Trim(), out port)) port = 0;
        }
        else host = left.Trim();

        if (port <= 0) port = OraclePort;
        return host.Length > 0 && service.Length > 0;
    }

    // [찾기:로컬오라클]
    /// <summary>
    /// 이 PC에 설치된 Oracle 인스턴스를 서비스 등록 기준으로 후보에 올린다.
    /// <b>서비스가 꺼져 있어도 목록에 나온다</b> — 포트 스캔만으로는 "없다"로 오해하게 되기 때문이다.
    /// 리스너 포트는 listener.ora 에서 읽고, 없으면 1521 로 가정한다.
    /// </summary>
    public static List<DbEndpoint> FromLocalOracleServices()
    {
        var list = new List<DbEndpoint>();
        var instances = TnsCatalog.LocalInstances();
        if (instances.Count == 0) return list;

        var ports = TnsCatalog.ListenerPorts();
        int port = ports.Count > 0 ? ports[0] : OraclePort;

        foreach (var inst in instances)
        {
            list.Add(new DbEndpoint
            {
                Kind = DbProviderKind.Oracle,
                Host = "localhost",
                Port = port,
                Instance = inst.Sid,
                Origin = "로컬서비스",
                State = inst.Up ? ProbeState.Reachable : ProbeState.ServiceStopped,
                Detail = inst.Up
                    ? $"로컬 인스턴스 구동 중 (서비스 {inst.ServiceName}, 시작 {inst.StartType})"
                    : $"⚠ {inst.StateText} — 설치돼 있으나 지금은 접속할 수 없습니다. " +
                      $"관리자 권한으로  net start {inst.ServiceName}  (리스너도 함께 시작) " +
                      $"[서비스 시작 유형: {inst.StartType}]",
            });
        }
        return list;
    }

    // [찾기:로컬MSSQL]
    /// <summary>
    /// 이 PC에 설치된 SQL Server 인스턴스를 서비스 등록 기준으로 후보에 올린다.
    ///
    /// 왜 필요한가 — 예전에는 로컬 MsSQL 이 목록에 아예 안 떴다. 발견 경로가
    /// ①등록된 DSN ②SSRP 브로드캐스트 ③서브넷 포트스캔 뿐이었는데,
    /// 로컬 SQL Server 는 보통 DSN 을 만들지 않고, 브로드캐스트에도 자기 자신은 잘 안 잡히며,
    /// 서브넷 스캔 대역(예: 192.168.200.0/24)에 자기 PC 가 없으면 그대로 누락된다.
    /// 정작 이관 타겟이 로컬인 경우가 많은데 도구가 그걸 못 보여주는 상태였다.
    /// Oracle 쪽은 이미 레지스트리 기반 <see cref="FromLocalOracleServices"/> 가 있었다 — 그 대칭이다.
    ///
    /// Oracle 과 같은 원칙: <b>서비스가 꺼져 있어도 목록에 낸다</b>.
    /// 포트 스캔만으로는 "설치 안 됨" 과 "지금 꺼져 있음" 을 구분할 수 없기 때문이다.
    /// </summary>
    public static List<DbEndpoint> FromLocalSqlServerServices()
    {
        var list = new List<DbEndpoint>();
        if (!OperatingSystem.IsWindows()) return list;

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
            if (key == null) return list;

            foreach (var instName in key.GetValueNames())
            {
                // 기본 인스턴스는 MSSQLSERVER, 명명 인스턴스는 그 이름이 그대로 값 이름이다.
                bool isDefault = instName.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase);
                string svcName = isDefault ? "MSSQLSERVER" : "MSSQL$" + instName;

                var (up, startType, stateText) = SqlServiceState(svcName, isDefault);

                list.Add(new DbEndpoint
                {
                    Kind = DbProviderKind.MsSql,
                    Host = "localhost",
                    // 기본 인스턴스만 1433 을 가정한다. 명명 인스턴스는 동적 포트라 단정하지 않는다
                    // (0 이면 접속 시 "localhost\인스턴스" 표기를 쓰게 된다).
                    Port = isDefault ? MsSqlPort : 0,
                    Instance = isDefault ? "" : instName,
                    Origin = "로컬서비스",
                    State = up ? ProbeState.Reachable : ProbeState.ServiceStopped,
                    Detail = up
                        ? $"로컬 인스턴스 구동 중 (서비스 {svcName}, 시작 {startType})"
                        : $"⚠ {stateText} — 설치돼 있으나 지금은 접속할 수 없습니다. " +
                          $"관리자 권한으로  net start {svcName}  [서비스 시작 유형: {startType}]",
                });
            }
        }
        catch { /* 레지스트리를 못 읽어도 나머지 발견 경로는 그대로 동작해야 한다 */ }
        return list;
    }

    // Oracle 쪽(OdbcCatalog.LocalInstances)과 같은 방식 — 프로세스 존재 + 레지스트리 시작유형.
    //   System.ServiceProcess.ServiceController 는 별도 NuGet 이 필요한데, 폐쇄망 반입 대상에
    //   런타임 의존을 하나라도 더 늘리지 않는 것이 이 저장소의 방침이라 쓰지 않는다.
    /// <summary>SQL Server 서비스의 구동 여부·시작 유형을 읽는다(서비스 키가 없으면 '미설치').</summary>
    private static (bool up, string startType, string stateText) SqlServiceState(string serviceName, bool isDefault)
    {
        string start = "알 수 없음";
        bool registered = false;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + serviceName);
            if (k != null)
            {
                registered = true;
                start = Convert.ToInt32(k.GetValue("Start") ?? 3) switch
                {
                    2 => "자동", 3 => "수동", 4 => "사용 안 함", _ => "알 수 없음",
                };
            }
        }
        catch { }

        if (!registered) return (false, "미설치", "서비스를 찾을 수 없음");

        // sqlservr.exe 는 기본·명명 인스턴스가 같은 이름으로 뜬다. 인스턴스별 구분은 못 하므로,
        // 여러 인스턴스가 설치된 PC 에서는 "구동 중" 이 과대 판정될 수 있다 —
        // 그래도 목록에서 빠지는 것보다 낫고, 실제 판정은 [선택 항목 접속 시험] 이 한다.
        bool up = ProcessRunning("sqlservr");
        return (up, start, up ? "서비스 실행 중" : "서비스 중지됨");
    }

    /// <summary>이름이 주어진 문자열로 시작하는 프로세스가 있는지.</summary>
    private static bool ProcessRunning(string namePrefix)
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    if (p.ProcessName.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch { }
            }
        }
        catch { }
        return false;
    }

    /// <summary>"host,1433" / "host\INSTANCE" / "host" 를 (호스트, 포트, 인스턴스)로 나눈다.</summary>
    private static (string host, int port, string instance) SplitSqlServerTarget(string server)
    {
        var s = (server ?? "").Trim();
        if (s.Length == 0) return ("", 0, "");
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s[4..];

        string instance = "";
        int slash = s.IndexOf('\\');
        if (slash >= 0) { instance = s[(slash + 1)..].Trim(); s = s[..slash]; }

        int port = 0;
        int comma = s.IndexOf(',');
        if (comma >= 0)
        {
            if (!int.TryParse(s[(comma + 1)..].Trim(), out port)) port = 0;
            s = s[..comma];
        }
        return (s.Trim(), port, instance);
    }
}
