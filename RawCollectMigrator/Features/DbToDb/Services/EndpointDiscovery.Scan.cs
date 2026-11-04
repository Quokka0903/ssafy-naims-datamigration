using System.Net;
using System.Net.Sockets;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>서브넷 스캔: 포트 열림 확인 뒤 MS SQL PRELOGIN · Oracle TNS 지문으로 종류를 가린다.</summary>
public static partial class EndpointDiscovery
{
    // ════════════════════════════════════════════════════════════════
    //  C층 — 서브넷 TCP 스캔 + 프로토콜 지문
    // ════════════════════════════════════════════════════════════════

    /// <summary>스캔 진행 상황.</summary>
    public sealed record ScanProgress(int Done, int Total, string Current);

    /// <summary>
    /// CIDR 대역의 각 호스트에 지정 포트로 TCP 연결을 시도하고, 열린 포트는 프로토콜 지문으로
    /// MsSQL/Oracle 여부를 확정한다.
    ///
    /// ⚠ 이 동작은 망 스캔이다. 폐쇄망이라도 IDS/방화벽 로그에 남으므로 <b>사전 승인</b> 후 실행할 것.
    /// 호출부(UI)가 대상 대역을 명시하고 사용자 확인을 받는 것을 전제로 한다.
    /// </summary>
    /// <param name="cidr">"192.168.111.0/24" 형식. /16 보다 넓으면 거부한다.</param>
    /// <param name="ports">시도할 포트(기본 <see cref="DefaultScanPorts"/>).</param>
    /// <param name="connectTimeoutMs">TCP 연결 타임아웃(기본 400ms).</param>
    /// <param name="concurrency">동시 시도 수(기본 64).</param>
    public static async Task<List<DbEndpoint>> ScanSubnetAsync(
        string cidr,
        int[]? ports = null,
        int connectTimeoutMs = 400,
        int concurrency = 64,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        ports ??= DefaultScanPorts;
        var hosts = ExpandCidr(cidr);
        var results = new List<DbEndpoint>();
        var gate = new SemaphoreSlim(Math.Max(1, concurrency));
        int done = 0, total = hosts.Count * ports.Length;
        var sync = new object();

        var tasks = new List<Task>();
        foreach (var host in hosts)
        {
            foreach (var port in ports)
            {
                ct.ThrowIfCancellationRequested();
                await gate.WaitAsync(ct);
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var ep = await ProbePortAsync(host, port, connectTimeoutMs, ct);
                        if (ep != null) lock (sync) results.Add(ep);
                    }
                    catch { /* 개별 호스트 실패는 무시 */ }
                    finally
                    {
                        gate.Release();
                        int d = Interlocked.Increment(ref done);
                        if (d % 16 == 0 || d == total)
                            progress?.Report(new ScanProgress(d, total, $"{host}:{port}"));
                    }
                }, ct));
            }
        }

        await Task.WhenAll(tasks);
        progress?.Report(new ScanProgress(total, total, "완료"));
        return results
            .OrderBy(r => r.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Port)
            .ToList();
    }

    /// <summary>호스트:포트 하나를 열어보고, 열려 있으면 프로토콜 지문까지 확인한다.</summary>
    private static async Task<DbEndpoint?> ProbePortAsync(
        string host, int port, int timeoutMs, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try { await tcp.ConnectAsync(host, port, cts.Token); }
        catch { return null; }   // 닫힘/필터됨 — 결과에 넣지 않는다
        if (!tcp.Connected) return null;

        // 포트 번호로 1차 추정한 뒤, 해당 프로토콜 지문을 시도한다.
        bool oraclePort = port is 1521 or 1522 or 1526 or 1531;
        if (oraclePort)
        {
            var (ok, detail, ver) = await OracleTnsFingerprintAsync(tcp, host, port, timeoutMs, ct);
            return new DbEndpoint
            {
                Kind = DbProviderKind.Oracle,
                Host = host,
                Port = port,
                Origin = "PortScan",
                Version = ver,
                State = ok ? ProbeState.Reachable : ProbeState.PortOpen,
                Detail = ok ? detail : "TCP 열림 — Oracle 리스너 응답 없음(다른 서비스일 수 있음)",
            };
        }

        var (mok, mver) = await MsSqlPreloginAsync(tcp, timeoutMs, ct);
        return new DbEndpoint
        {
            Kind = DbProviderKind.MsSql,
            Host = host,
            Port = port,
            Origin = "PortScan",
            Version = mver,
            State = mok ? ProbeState.Reachable : ProbeState.PortOpen,
            Detail = mok
                ? "TDS PRELOGIN 응답 확인" + (mver.Length > 0 ? $" · {mver}" : "")
                : "TCP 열림 — TDS 응답 없음(다른 서비스일 수 있음)",
        };
    }

    /// <summary>
    /// TDS PRELOGIN 패킷을 보내 SQL Server 인지 확인하고 버전을 회수한다.
    /// 패킷: 8바이트 TDS 헤더(type 0x12) + 옵션 토큰(VERSION=0) + 종료(0xFF) + 6바이트 버전 데이터.
    /// 응답이 type 0x04 면 SQL Server 확정이며, VERSION 토큰에서 major.minor.build 를 읽는다.
    /// </summary>
    private static async Task<(bool ok, string version)> MsSqlPreloginAsync(
        TcpClient tcp, int timeoutMs, CancellationToken ct)
    {
        try
        {
            // 옵션 스트림: [토큰0=VERSION][offset 2B BE][len 2B BE][0xFF] + 데이터 6B
            const int OptionHeader = 5 + 1;   // 토큰 1개 + 종료자
            var payload = new byte[OptionHeader + 6];
            payload[0] = 0x00;                              // VERSION
            payload[1] = 0x00; payload[2] = OptionHeader;   // offset (BE)
            payload[3] = 0x00; payload[4] = 0x06;           // length (BE)
            payload[5] = 0xFF;                              // TERMINATOR
            // 데이터 6바이트는 0 으로 둔다(클라이언트 버전 미상 표기).

            var packet = new byte[8 + payload.Length];
            packet[0] = 0x12;                       // PRELOGIN
            packet[1] = 0x01;                       // EOM
            packet[2] = (byte)(packet.Length >> 8); // length (BE)
            packet[3] = (byte)(packet.Length & 0xFF);
            packet[6] = 0x01;                       // packet id
            Buffer.BlockCopy(payload, 0, packet, 8, payload.Length);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var ns = tcp.GetStream();
            await ns.WriteAsync(packet, cts.Token);
            await ns.FlushAsync(cts.Token);

            var buf = new byte[512];
            int n = await ns.ReadAsync(buf, cts.Token);
            if (n < 9 || buf[0] != 0x04) return (false, "");

            // 응답 옵션 스트림에서 VERSION 토큰을 찾는다(오프셋은 페이로드 시작 기준).
            int p = 8;
            while (p + 4 < n && buf[p] != 0xFF)
            {
                byte token = buf[p];
                int off = (buf[p + 1] << 8) | buf[p + 2];
                int len = (buf[p + 3] << 8) | buf[p + 4];
                if (token == 0x00 && len >= 6 && 8 + off + 6 <= n)
                {
                    int d = 8 + off;
                    int major = buf[d], minor = buf[d + 1];
                    int build = (buf[d + 2] << 8) | buf[d + 3];
                    return (true, $"{major}.{minor}.{build}");
                }
                p += 5;
            }
            return (true, "");   // PRELOGIN 응답은 왔으나 버전 토큰 해석 실패
        }
        catch { return (false, ""); }
    }

    /// <summary>
    /// TNS CONNECT 패킷을 보내 Oracle 리스너인지 확인한다.
    /// 존재하지 않는 SERVICE_NAME 을 요청하므로 리스너는 REFUSE(타입 4)로 ORA-12514 를 돌려주는데,
    /// <b>그 응답 자체가 리스너 생존의 증거</b>다. ACCEPT/RESEND/REDIRECT 도 마찬가지로 인정한다.
    /// (서비스명 목록은 원격에서 얻을 수 없다 — lsnrctl services 는 로컬 OS 인증이 필요하다.)
    /// </summary>
    private static async Task<(bool ok, string detail, string version)> OracleTnsFingerprintAsync(
        TcpClient tcp, string host, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            var connectData =
                $"(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST={host})(PORT={port}))" +
                "(CONNECT_DATA=(SERVICE_NAME=__naims_probe__)(CID=(PROGRAM=)(HOST=)(USER=))))";
            var cd = Encoding.ASCII.GetBytes(connectData);

            const int HeaderLen = 58;   // 표준 CONNECT 헤더 크기(연결데이터 오프셋)
            var packet = new byte[HeaderLen + cd.Length];
            int total = packet.Length;

            packet[0] = (byte)(total >> 8); packet[1] = (byte)(total & 0xFF);  // 전체 길이
            packet[4] = 0x01;                                                   // 타입 = CONNECT
            packet[8] = 0x01; packet[9] = 0x3A;   // version 314
            packet[10] = 0x01; packet[11] = 0x2C; // version compatible 300
            packet[14] = 0x08; packet[15] = 0x00; // SDU 2048
            packet[16] = 0x7F; packet[17] = 0xFF; // TDU
            packet[18] = 0x4F; packet[19] = 0x98; // NT 프로토콜 특성
            packet[22] = 0x00; packet[23] = 0x01; // hardware 1
            packet[24] = (byte)(cd.Length >> 8); packet[25] = (byte)(cd.Length & 0xFF); // 연결데이터 길이
            packet[26] = 0x00; packet[27] = HeaderLen;                                   // 연결데이터 오프셋
            Buffer.BlockCopy(cd, 0, packet, HeaderLen, cd.Length);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            var ns = tcp.GetStream();
            await ns.WriteAsync(packet, cts.Token);
            await ns.FlushAsync(cts.Token);

            var buf = new byte[2048];
            int n = await ns.ReadAsync(buf, cts.Token);
            if (n < 5) return (false, "", "");

            byte type = buf[4];
            string text = Encoding.ASCII.GetString(buf, 0, n);
            string ora = "";
            var m = System.Text.RegularExpressions.Regex.Match(text, @"ORA-\d{5}");
            if (m.Success) ora = m.Value;

            return type switch
            {
                2 => (true, "TNS ACCEPT — 리스너 응답 확인", ""),
                4 => (true, $"TNS REFUSE — 리스너 확인{(ora.Length > 0 ? $" ({ora})" : "")}", ""),
                5 => (true, "TNS REDIRECT — 리스너 확인", ""),
                11 => (true, "TNS RESEND — 리스너 확인", ""),
                _ => (true, $"TNS 응답(타입 {type}) — 리스너 추정", ""),
            };
        }
        catch { return (false, "", ""); }
    }

    /// <summary>CIDR 문자열을 호스트 IP 문자열 목록으로 전개한다(네트워크·브로드캐스트 주소 제외).</summary>
    /// <exception cref="ArgumentException">형식이 틀렸거나 /16 보다 넓은 대역일 때.</exception>
    public static List<string> ExpandCidr(string cidr)
    {
        var parts = (cidr ?? "").Trim().Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var baseIp) ||
            !int.TryParse(parts[1], out int bits) || bits is < 8 or > 32)
            throw new ArgumentException($"CIDR 형식이 아닙니다: '{cidr}' (예: 192.168.111.0/24)");

        if (bits < 16)
            throw new ArgumentException($"대역이 너무 넓습니다(/{bits}). /16 이상으로 좁혀 주세요 — " +
                                        "넓은 스캔은 시간도 오래 걸리고 망에 부담을 줍니다.");

        var b = baseIp.GetAddressBytes();
        uint start = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        uint mask = bits == 0 ? 0 : uint.MaxValue << (32 - bits);
        uint net = start & mask;
        uint bcast = net | ~mask;

        var list = new List<string>();
        if (bits == 32) { list.Add(baseIp.ToString()); return list; }

        for (uint a = net + 1; a < bcast; a++)
            list.Add($"{(a >> 24) & 0xFF}.{(a >> 16) & 0xFF}.{(a >> 8) & 0xFF}.{a & 0xFF}");
        return list;
    }
}
