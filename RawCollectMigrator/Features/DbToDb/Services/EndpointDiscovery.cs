using Microsoft.Data.SqlClient;
using Oracle.ManagedDataAccess.Client;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// ════════════════════════════════════════════════════════════════════════════
//  [가이드:연결탐색] [GUIDE:ENDPOINT-DISCOVERY] [찾기:연결탐색] [찾기:포트스캔]
//  ▣ 이 파일 = "이 망에 붙을 수 있는 DB 가 어디 있나" 를 4개 층으로 찾는다.
//     A층 로컬 카탈로그 : ODBC DSN + tnsnames.ora        → 부작용 0
//     B층 무설정 발견   : SQL Server Browser UDP 1434    → 브로드캐스트 1회
//     C층 서브넷 스캔   : TCP 1433/1521 + 프로토콜 지문  → ★사전 승인 필요
//     D층 접속 판정     : 자격증명 1회 시도 + 에러 분류  → ★계정 잠금 주의
//
//  ▶ "포트가 열렸다" ≠ "DB 다" ≠ "붙을 수 있다" — 세 가지를 ProbeState 로 구분한다.
//  ▶ 에러코드가 곧 정보다: 로그인 실패(18456/ORA-01017)는 "서버 실재 확정"이라는 뜻이라
//    Unreachable 이 아니라 AuthRequired 로 승격한다.
//  ▶ [찾기:잠금가드] 계정 잠금(18486/ORA-28000)이 한 번이라도 나온 호스트는
//    이후 시도를 전면 차단한다. 서비스 계정을 잠그면 현장 운영이 멈춘다.
// ════════════════════════════════════════════════════════════════════════════

/// <summary>A~D 4개 층으로 접속 가능한 DB 엔드포인트를 찾는다.</summary>
public static partial class EndpointDiscovery
{
    /// <summary>MsSQL 기본 포트.</summary>
    public const int MsSqlPort = 1433;
    /// <summary>Oracle 리스너 기본 포트.</summary>
    public const int OraclePort = 1521;

    /// <summary>스캔 기본 포트 집합(현장 관행상 쓰이는 대체 포트 포함).</summary>
    public static readonly int[] DefaultScanPorts = { 1433, 1521, 1522, 1526 };

    // [찾기:잠금가드] 계정 잠김이 관측된 호스트 — 이후 어떤 시도도 하지 않는다.
    private static readonly HashSet<string> LockedHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>잠금 가드에 걸린 호스트 목록(진단 표시용).</summary>
    public static IReadOnlyCollection<string> LockedOut => LockedHosts;

    /// <summary>잠금 가드를 해제한다(사용자가 계정 잠금을 푼 뒤 재시도할 때만).</summary>
    public static void ClearLockGuard() => LockedHosts.Clear();

    // ════════════════════════════════════════════════════════════════
    //  D층 — 자격증명 접속 판정
    // ════════════════════════════════════════════════════════════════

    /// <summary>
    /// 실제 자격증명으로 1회 접속을 시도해 상태를 확정한다.
    /// 에러 코드를 분류해, 로그인 실패도 "서버 실재 확정(AuthRequired)"이라는 정보로 승격한다.
    ///
    /// ⚠ [찾기:잠금가드] 계정 잠금이 관측된 호스트는 이후 시도를 전면 차단한다.
    /// 자격증명을 자동 조합해 여러 번 던지지 않는다 — 호출부가 사용자 입력 1세트만 넘겨야 한다.
    /// </summary>
    /// <param name="ep">판정할 엔드포인트(상태가 갱신된다).</param>
    /// <param name="mode">ODBC/다이렉트.</param>
    /// <param name="user">계정.</param>
    /// <param name="password">비밀번호.</param>
    /// <param name="integrated">MsSQL 통합 인증 사용 여부.</param>
    public static async Task ProbeCredentialsAsync(
        DbEndpoint ep, DbConnectionMode mode, string user, string password,
        bool integrated = false, CancellationToken ct = default)
    {
        var hostKey = ep.Host.Length > 0 ? ep.Host : ep.Dsn;
        if (LockedHosts.Contains(hostKey))
        {
            ep.State = ProbeState.Locked;
            ep.Detail = "계정 잠김이 관측된 호스트 — 추가 시도를 차단했습니다(잠금 해제 후 가드 초기화 필요).";
            return;
        }

        var connStr = ep.BuildConnectionString(mode, user, password, integrated);
        try
        {
            await using var cn = DbProvider.CreateConnection(ep.Kind, mode, connStr);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(8000);
            await cn.OpenAsync(cts.Token);

            using var cmd = cn.CreateCommand();
            cmd.CommandText = DbProvider.VersionSql(ep.Kind);
            var v = await cmd.ExecuteScalarAsync(cts.Token);
            ep.State = ProbeState.Connected;
            ep.Version = FirstLine(Convert.ToString(v) ?? "");
            ep.Detail = "접속 성공 · " + ep.Version;
            var summary = await SummarizeAsync(ep, mode, connStr, cn, user, ct);
            if (summary.Length > 0) ep.Detail += " · " + summary;
        }
        catch (SqlException sx) { Classify(ep, hostKey, sx.Number, sx.Message); }
        catch (OracleException ox) { Classify(ep, hostKey, -ox.Number, ox.Message); }
        catch (System.Data.Odbc.OdbcException oe) { ClassifyText(ep, hostKey, oe.Message); }
        catch (OperationCanceledException)
        {
            ep.State = ProbeState.Unreachable;
            ep.Detail = "응답 시간 초과";
        }
        catch (Exception ex) { ClassifyText(ep, hostKey, ex.Message); }
    }

    /// <summary>SQL Server / Oracle 오류 번호를 상태로 분류한다(Oracle 은 음수로 전달).</summary>
    private static void Classify(DbEndpoint ep, string hostKey, int number, string message)
    {
        switch (number)
        {
            // ── MsSQL ──
            case 18456:  // 로그인 실패 → 서버는 확실히 있다
                ep.State = ProbeState.AuthRequired;
                ep.Detail = "서버 실재 확정 — 로그인 실패(18456). 계정/비밀번호만 맞추면 됩니다.";
                return;
            case 4060:   // DB 열기 실패
                ep.State = ProbeState.WrongDatabase;
                ep.Detail = "로그인은 되었으나 지정 DB 접근 불가(4060) — DB명을 확인하세요.";
                return;
            case 18486:  // 계정 잠김
                LockedHosts.Add(hostKey);
                ep.State = ProbeState.Locked;
                ep.Detail = "⚠ 계정 잠김(18486) — 이 호스트에 대한 추가 시도를 중단했습니다.";
                return;

            // ── Oracle (음수로 전달) ──
            case -1017:  // 잘못된 계정
                ep.State = ProbeState.AuthRequired;
                ep.Detail = "서버 실재 확정 — ORA-01017 잘못된 계정. 계정/비밀번호만 맞추면 됩니다.";
                return;
            case -12514: // 리스너가 서비스명을 모름
                ep.State = ProbeState.WrongDatabase;
                ep.Detail = "리스너 정상, 서비스명 불일치(ORA-12514) — SERVICE_NAME 을 확인하세요.";
                return;
            case -28000: // 계정 잠김
                LockedHosts.Add(hostKey);
                ep.State = ProbeState.Locked;
                ep.Detail = "⚠ 계정 잠김(ORA-28000) — 이 호스트에 대한 추가 시도를 중단했습니다.";
                return;
            case -12541: // 리스너 없음
                ep.State = ProbeState.Unreachable;
                ep.Detail = "리스너 없음(ORA-12541)";
                return;
        }
        ClassifyText(ep, hostKey, message);
    }

    /// <summary>번호를 못 얻는 경로(ODBC 등)에서 메시지 텍스트로 분류한다.</summary>
    private static void ClassifyText(DbEndpoint ep, string hostKey, string message)
    {
        var m = message ?? "";
        if (m.Contains("ORA-28000") || m.Contains("18486") || m.Contains("locked", StringComparison.OrdinalIgnoreCase))
        {
            LockedHosts.Add(hostKey);
            ep.State = ProbeState.Locked;
            ep.Detail = "⚠ 계정 잠김 — 이 호스트에 대한 추가 시도를 중단했습니다. " + FirstLine(m);
            return;
        }
        if (m.Contains("ORA-01017") || m.Contains("18456") ||
            m.Contains("Login failed", StringComparison.OrdinalIgnoreCase))
        {
            ep.State = ProbeState.AuthRequired;
            ep.Detail = "서버 실재 확정 — 로그인 실패. 계정/비밀번호만 맞추면 됩니다. " + FirstLine(m);
            return;
        }
        if (m.Contains("ORA-12514") || m.Contains("4060"))
        {
            ep.State = ProbeState.WrongDatabase;
            ep.Detail = "서비스/DB 이름 불일치. " + FirstLine(m);
            return;
        }
        if (m.Contains("IM002"))   // ODBC: DSN 없음
        {
            ep.State = ProbeState.Unreachable;
            ep.Detail = "DSN 을 찾을 수 없음(IM002) — 비트수(32/64) 불일치일 수 있습니다. " + FirstLine(m);
            return;
        }
        ep.State = ProbeState.Unreachable;
        ep.Detail = FirstLine(m);
    }

    private static string FirstLine(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var line = s.Split('\n')[0].Trim();
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    /// <summary>같은 대상을 가리키는 중복 후보를 합친다(확신이 강한 상태·정보 많은 쪽을 남긴다).</summary>
    public static List<DbEndpoint> Merge(params IEnumerable<DbEndpoint>[] sets)
    {
        var byKey = new Dictionary<string, DbEndpoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in sets)
        {
            foreach (var e in set)
            {
                var key = e.Dsn.Length > 0
                    ? $"dsn:{e.Dsn}"
                    : $"{e.Kind}:{e.Host}:{e.Port}:{e.Instance}";
                if (!byKey.TryGetValue(key, out var cur)) { byKey[key] = e; continue; }
                // 상태가 더 확실한 쪽을 남기되, 버전 정보는 있는 쪽에서 가져온다.
                if (e.State > cur.State)
                {
                    if (cur.Version.Length > 0 && e.Version.Length == 0) e.Version = cur.Version;
                    byKey[key] = e;
                }
                else if (cur.Version.Length == 0 && e.Version.Length > 0) cur.Version = e.Version;
            }
        }
        return byKey.Values
            .OrderBy(e => e.KindText)
            .ThenBy(e => e.Host, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Port)
            .ToList();
    }
}
