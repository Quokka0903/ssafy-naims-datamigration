using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>망에서 찾기: SQL Server Browser(UDP 1434) 방송 응답 · 이 PC 의 IPv4 대역.</summary>
public static partial class EndpointDiscovery
{
    // ════════════════════════════════════════════════════════════════
    //  B층 — SQL Server Browser (UDP 1434, SSRP) 무설정 발견
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// UDP 1434 에 SSRP 열거 요청(0x02)을 브로드캐스트해 응답한 SQL Server 인스턴스를 모은다.
    /// 응답에는 호스트명·인스턴스명·버전·<b>실제 TCP 포트</b>가 들어 있어, 명명 인스턴스의
    /// 동적 포트까지 알 수 있다.
    ///
    /// ⚠ SQL Browser 서비스가 꺼져 있거나 UDP 1434 가 막히면 응답이 없다 — "없음"이 아니라
    /// "확인 불가"이므로, C층 포트 스캔과 병행해야 한다.
    /// </summary>
    /// <param name="timeoutMs">응답 수집 시간(기본 1.5초).</param>
    public static async Task<List<DbEndpoint>> DiscoverSqlBrowserAsync(
        int timeoutMs = 1500, CancellationToken ct = default)
    {
        var found = new Dictionary<string, DbEndpoint>(StringComparer.OrdinalIgnoreCase);

        var targets = new List<IPAddress> { IPAddress.Broadcast };
        targets.AddRange(DirectedBroadcasts());

        using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
        try { udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0)); } catch { /* 이미 바인드됨 */ }

        var req = new byte[] { 0x02 };   // CLNT_UCAST_EX — 전체 인스턴스 열거
        foreach (var t in targets)
        {
            try { await udp.SendAsync(req, req.Length, new IPEndPoint(t, 1434)); }
            catch { /* 특정 인터페이스 실패는 무시 */ }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(timeoutMs);
        try
        {
            while (!timeout.IsCancellationRequested)
            {
                var res = await udp.ReceiveAsync(timeout.Token);
                foreach (var ep in ParseSsrp(res.Buffer, res.RemoteEndPoint.Address.ToString()))
                    found[$"{ep.Host}|{ep.Instance}|{ep.Port}"] = ep;
            }
        }
        catch (OperationCanceledException) { /* 수집 시간 종료 — 정상 */ }
        catch (Exception) { /* 소켓 오류는 결과 없음으로 처리 */ }

        return found.Values.ToList();
    }

    /// <summary>
    /// SSRP 응답을 파싱한다.
    /// 형식: [0x05][길이 2바이트 LE][ASCII 본문]
    /// 본문: "ServerName;SRV;InstanceName;MSSQLSERVER;IsClustered;No;Version;15.0.2000.5;tcp;1433;;" 반복
    /// </summary>
    private static IEnumerable<DbEndpoint> ParseSsrp(byte[] buf, string fromIp)
    {
        var result = new List<DbEndpoint>();
        if (buf.Length < 3 || buf[0] != 0x05) return result;

        int len = buf[1] | (buf[2] << 8);
        len = Math.Min(len, buf.Length - 3);
        if (len <= 0) return result;

        var text = Encoding.ASCII.GetString(buf, 3, len);
        foreach (var block in text.Split(";;", StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = block.Split(';');
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < parts.Length; i += 2)
                map[parts[i].Trim()] = parts[i + 1].Trim();

            if (map.Count == 0) continue;
            map.TryGetValue("ServerName", out var srv);
            map.TryGetValue("InstanceName", out var inst);
            map.TryGetValue("Version", out var ver);
            map.TryGetValue("tcp", out var tcp);

            if (!int.TryParse(tcp, out int port)) port = 0;
            bool isDefault = string.Equals(inst, "MSSQLSERVER", StringComparison.OrdinalIgnoreCase);

            result.Add(new DbEndpoint
            {
                Kind = DbProviderKind.MsSql,
                Host = string.IsNullOrWhiteSpace(srv) ? fromIp : srv!,
                Port = port,
                Instance = isDefault ? "" : (inst ?? ""),
                Origin = "UDP1434",
                Version = ver ?? "",
                State = ProbeState.Reachable,
                Detail = $"SQL Browser 응답 ({fromIp})"
                       + (map.TryGetValue("IsClustered", out var cl) && cl.Equals("Yes", StringComparison.OrdinalIgnoreCase)
                          ? " · 클러스터" : ""),
            });
        }
        return result;
    }

    /// <summary>로컬 IPv4 인터페이스의 디렉티드 브로드캐스트 주소 목록.</summary>
    private static List<IPAddress> DirectedBroadcasts()
    {
        var list = new List<IPAddress>();
        foreach (var (ip, mask) in LocalIpv4())
        {
            try
            {
                var b = ip.GetAddressBytes();
                var m = mask.GetAddressBytes();
                for (int i = 0; i < 4; i++) b[i] = (byte)(b[i] | ~m[i]);
                list.Add(new IPAddress(b));
            }
            catch { }
        }
        return list;
    }

    /// <summary>동작 중인 IPv4 인터페이스의 (주소, 넷마스크) 목록.</summary>
    public static List<(IPAddress Ip, IPAddress Mask)> LocalIpv4()
    {
        var list = new List<(IPAddress, IPAddress)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (ua.IPv4Mask == null || Equals(ua.IPv4Mask, IPAddress.Any)) continue;
                    list.Add((ua.Address, ua.IPv4Mask));
                }
            }
        }
        catch { }
        return list;
    }

    /// <summary>이 PC가 속한 서브넷을 CIDR 문자열로 돌려준다(스캔 기본 대상 제안용).</summary>
    public static List<string> LocalSubnets()
    {
        var result = new List<string>();
        foreach (var (ip, mask) in LocalIpv4())
        {
            var mb = mask.GetAddressBytes();
            int bits = mb.Sum(b => CountBits(b));
            var ib = ip.GetAddressBytes();
            for (int i = 0; i < 4; i++) ib[i] = (byte)(ib[i] & mb[i]);
            var cidr = $"{new IPAddress(ib)}/{bits}";
            if (!result.Contains(cidr)) result.Add(cidr);
        }
        return result;
    }

    private static int CountBits(byte b)
    {
        int n = 0;
        for (int i = 0; i < 8; i++) if ((b & (1 << i)) != 0) n++;
        return n;
    }
}
