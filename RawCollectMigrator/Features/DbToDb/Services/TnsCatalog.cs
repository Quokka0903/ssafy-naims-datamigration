using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// tnsnames.ora 를 찾아 파싱한다.
///
/// Oracle DSN 은 실제 호스트를 갖고 있지 않고 TNS 별칭만 저장한다. 그래서 별칭을 풀지 못하면
/// "이 PC 가 어느 Oracle 에 붙는가"를 알 수 없다. 탐색 순서는 Oracle 클라이언트 관례를 따른다:
///   ① %TNS_ADMIN%
///   ② 레지스트리 HKLM\SOFTWARE\ORACLE\KEY_* 의 ORACLE_HOME\network\admin
///   ③ %ORACLE_HOME%\network\admin
/// </summary>
public static class TnsCatalog
{
    /// <summary>탐색 대상 tnsnames.ora 경로 목록(존재하는 것만, 중복 제거).</summary>
    public static IReadOnlyList<string> LocateFiles()
    {
        var found = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var p = Path.Combine(dir, "tnsnames.ora");
                if (File.Exists(p) && seen.Add(Path.GetFullPath(p))) found.Add(p);
            }
            catch { }
        }

        TryAdd(Environment.GetEnvironmentVariable("TNS_ADMIN"));

        foreach (var home in OracleHomes())
        {
            TryAdd(Path.Combine(home, "network", "admin"));
            TryAdd(Path.Combine(home, "NETWORK", "ADMIN"));
        }

        var oh = Environment.GetEnvironmentVariable("ORACLE_HOME");
        if (!string.IsNullOrWhiteSpace(oh)) TryAdd(Path.Combine(oh, "network", "admin"));

        return found;
    }

    /// <summary>레지스트리에서 ORACLE_HOME 경로들을 모은다(32/64 양쪽).</summary>
    public static IReadOnlyList<string> OracleHomes()
    {
        var homes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var oracle = baseKey.OpenSubKey(@"SOFTWARE\ORACLE");
                if (oracle == null) continue;
                foreach (var sub in oracle.GetSubKeyNames())
                {
                    if (!sub.StartsWith("KEY_", StringComparison.OrdinalIgnoreCase)) continue;
                    using var k = oracle.OpenSubKey(sub);
                    var home = Convert.ToString(k?.GetValue("ORACLE_HOME")) ?? "";
                    if (home.Length > 0 && Directory.Exists(home) && seen.Add(home)) homes.Add(home);
                }
            }
            catch { }
        }
        return homes;
    }

    // [찾기:로컬오라클]
    /// <summary>
    /// 이 PC에 설치된 Oracle 인스턴스를 레지스트리 서비스 키에서 찾는다(서비스가 꺼져 있어도 잡힌다).
    /// 반환값은 (SID, 서비스 시작유형, 인스턴스 구동 중, 리스너 구동 중).
    ///
    /// 왜 필요한가: 리스너가 꺼져 있으면 포트 스캔·접속 판정으로는 아무것도 안 잡혀
    /// "이 PC 에 Oracle 이 없다"로 오해하게 된다. 실제로는 설치돼 있고 켜기만 하면 되는 경우가 많다.
    /// </summary>
    public static IReadOnlyList<LocalOracleInstance> LocalInstances()
    {
        var list = new List<LocalOracleInstance>();
        bool instanceUp = ProcessRunning("oracle");
        bool listenerUp = ProcessRunning("tnslsnr");

        try
        {
            using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (svc == null) return list;

            foreach (var name in svc.GetSubKeyNames())
            {
                if (!name.StartsWith("OracleService", StringComparison.OrdinalIgnoreCase)) continue;
                var sid = name["OracleService".Length..];
                if (sid.Length == 0) continue;

                int start = 3;
                try
                {
                    using var k = svc.OpenSubKey(name);
                    start = Convert.ToInt32(k?.GetValue("Start") ?? 3);
                }
                catch { }

                list.Add(new LocalOracleInstance(
                    sid,
                    start switch { 2 => "자동", 3 => "수동", 4 => "사용 안 함", _ => "?" },
                    instanceUp, listenerUp,
                    "OracleService" + sid));
            }
        }
        catch { }
        return list;
    }

    /// <summary>listener.ora 에 적힌 수신 포트 목록(중복 제거). 없으면 빈 목록.</summary>
    public static IReadOnlyList<int> ListenerPorts()
    {
        var ports = new List<int>();
        foreach (var home in OracleHomes())
        {
            foreach (var dir in new[] { Path.Combine(home, "network", "admin"), Path.Combine(home, "NETWORK", "ADMIN") })
            {
                try
                {
                    var f = Path.Combine(dir, "listener.ora");
                    if (!File.Exists(f)) continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\(\s*PORT\s*=\s*(\d+)\s*\)", RegexOptions.IgnoreCase))
                        if (int.TryParse(m.Groups[1].Value, out var p) && !ports.Contains(p)) ports.Add(p);
                }
                catch { }
            }
        }
        return ports;
    }

    private static bool ProcessRunning(string name)
    {
        try { return System.Diagnostics.Process.GetProcessesByName(name).Length > 0; }
        catch { return false; }
    }

    /// <summary>찾은 모든 tnsnames.ora 를 파싱해 항목 목록을 돌려준다.</summary>
    public static IReadOnlyList<TnsEntry> ReadAll()
    {
        var list = new List<TnsEntry>();
        foreach (var f in LocateFiles())
        {
            try { list.AddRange(Parse(File.ReadAllText(f), f)); }
            catch { /* 읽기 실패한 파일은 건너뛴다 */ }
        }
        return list;
    }

    private static readonly Regex HostRx    = new(@"\(\s*HOST\s*=\s*([^)\s]+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PortRx    = new(@"\(\s*PORT\s*=\s*(\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ServiceRx = new(@"\(\s*(?:SERVICE_NAME|SID)\s*=\s*([^)\s]+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// tnsnames.ora 본문을 파싱한다. 괄호 균형으로 항목 경계를 잡고, 각 항목에서
    /// HOST/PORT/SERVICE_NAME(또는 SID)을 정규식으로 뽑는다.
    /// 주석(#)과 IFILE 등 지시문은 무시한다.
    /// </summary>
    public static IReadOnlyList<TnsEntry> Parse(string text, string sourceFile = "")
    {
        var result = new List<TnsEntry>();
        if (string.IsNullOrEmpty(text)) return result;

        var body = StripComments(text);
        int i = 0;
        while (i < body.Length)
        {
            // 별칭 = 여는 괄호 앞의 '=' 왼쪽 토큰
            int open = body.IndexOf('(', i);
            if (open < 0) break;

            int eq = body.LastIndexOf('=', open);
            if (eq < 0) { i = open + 1; continue; }

            var alias = ReadAlias(body, eq);
            int j = FindEntryEnd(body, open);
            var entry = body[open..Math.Min(j, body.Length)];
            i = j > open ? j : open + 1;

            if (TryCreateEntry(alias, entry, sourceFile) is { } e) result.Add(e);
        }
        return result;
    }

    /// <summary>줄 단위 '#' 주석을 지운다.</summary>
    private static string StripComments(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw;
            int h = line.IndexOf('#');
            if (h >= 0) line = line[..h];
            sb.Append(line).Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>'=' 왼쪽, 줄 시작 또는 ')' 뒤까지의 토큰. 별칭에 콤마(여러 별칭)가 붙으면 첫 것만 쓴다.</summary>
    private static string ReadAlias(string body, int eq)
    {
        int start = eq - 1;
        while (start >= 0 && body[start] != '\n' && body[start] != ')') start--;
        var alias = body[(start + 1)..eq].Trim();
        if (alias.Contains(',')) alias = alias.Split(',')[0].Trim();
        return alias;
    }

    /// <summary>괄호 균형으로 항목 본문 끝(닫는 괄호 다음 위치)을 찾는다. 닫히지 않으면 본문 끝.</summary>
    private static int FindEntryEnd(string body, int open)
    {
        int depth = 0, j = open;
        for (; j < body.Length; j++)
        {
            if (body[j] == '(') depth++;
            else if (body[j] == ')') { depth--; if (depth == 0) { j++; break; } }
        }
        return j;
    }

    /// <summary>항목 하나를 접속 후보로 만든다. 접속 대상이 아니면(리스너 정의 · 바인드 주소 · IFILE 등) null.</summary>
    private static TnsEntry? TryCreateEntry(string alias, string entry, string sourceFile)
    {
        if (alias.Length == 0 || alias.Contains('(') || alias.Contains(')')) return null;
        if (alias.Equals("IFILE", StringComparison.OrdinalIgnoreCase)) return null;

        var hm = HostRx.Match(entry);
        if (!hm.Success) return null;   // ADDRESS 가 없는 항목(파라미터 블록 등)은 제외
        var pm = PortRx.Match(entry);
        var sm = ServiceRx.Match(entry);

        // [찾기:리스너정의제외] CONNECT_DATA 없이 ADDRESS 만 있는 항목은 "접속 대상"이 아니라
        //   리스너 자신의 수신 주소 정의다(예: LISTENER_NAIMS12 = (ADDRESS=...(HOST=0.0.0.0)(PORT=1522))).
        //   이걸 후보로 내보내면 0.0.0.0 같은 접속 불가 주소가 목록에 섞인다.
        if (!sm.Success) return null;

        var host = hm.Groups[1].Value;
        if (host is "0.0.0.0" or "::" ) return null;   // 바인드 전용 주소

        return new TnsEntry(
            alias,
            host,
            pm.Success && int.TryParse(pm.Groups[1].Value, out var port) ? port : 1521,
            sm.Groups[1].Value,
            sourceFile);
    }
}
