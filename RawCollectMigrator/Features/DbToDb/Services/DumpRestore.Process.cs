using System.Diagnostics;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>imp/impdp 대리 실행: 접속 문자열 변환 · parfile · 프로세스 · 종료 코드 해석.</summary>
public static partial class DumpRestore
{
    /// <summary>
    /// [찾기:종료코드해석] imp/impdp 종료 코드를 해석해 "완료 여부"를 정한다.
    ///   0 = 오류 없이 완료 / 5(impdp) = 완료했으나 무해할 수 있는 오류 포함(예: 이미 존재 ORA-31684)
    ///   그 외 = 실패로 간주.
    ///   ※ classic imp 는 경고가 있으면 흔히 종료코드 1(EX_OKWARN)을 낸다 — 데이터는 적재된 경우가 많아
    ///     '완료(경고)'로 보고 로그 확인을 안내한다.
    /// </summary>
    private static bool InterpretExit(int code, string logPath, Action<string> log)
    {
        log($"── 종료 코드 = {code}");
        if (code == 0) { log("── 결과: 오류 없이 완료 ✓"); return true; }
        if (code == 1 || code == 5)
        {
            log("── 결과: 완료(경고/무해한 오류 포함 가능 — 예: 이미 존재·일부 FK 제약 스킵). 로그 확인:");
            log("   " + logPath);
            return true;
        }
        log($"!! 결과: 실패로 간주(코드 {code}). 로그를 확인하세요: {logPath}");
        return false;
    }

    /// <summary>
    /// [찾기:디렉터리객체] impdp 가 읽을 수 있도록, 덤프 폴더를 가리키는 DIRECTORY 객체를 CREATE 한다.
    /// DbaConnect(user/pwd@host:port/service)를 관리형 접속문자열로 변환해 접속한다.
    /// </summary>
    private static async Task CreateDirectoryObjectAsync(
        string dbaConnect, string dumpDir, Action<string> log, CancellationToken ct)
    {
        var managed = ImpConnectToManaged(dbaConnect);
        await using var conn = DbProvider.CreateConnection(DbProviderKind.Oracle, DbConnectionMode.Direct, managed);
        await conn.OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        // 경로에 작은따옴표가 들어갈 일은 거의 없지만 방어적으로 이스케이프.
        var safeDir = dumpDir.Replace("'", "''");
        cmd.CommandText = $"CREATE OR REPLACE DIRECTORY {RestoreDirObject} AS '{safeDir}'";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// [찾기:접속변환] imp 형식(user/pwd@host:port/service)을 관리형 드라이버 접속문자열로 변환.
    /// 예: system/&lt;비밀번호&gt;@localhost:1522/NAIMS12
    ///   → User Id="system";Password="&lt;비밀번호&gt;";Data Source="localhost:1522/NAIMS12";
    /// 분리 규칙: 접속대상은 **마지막 @** 뒤(암호에 @ 가 있어도 호스트부엔 @ 가 없음),
    /// 사용자/암호는 **첫 /** 로 나눈다(사용자명엔 / 가 없고 암호엔 올 수 있음).
    /// 값은 큰따옴표로 인용해 암호의 ';' 등 특수문자가 접속문자열을 깨뜨리지 않게 한다.
    /// 분리가 모호한 입력(@·/ 누락, 빈 조각)은 명확한 메시지로 실패시킨다.
    /// </summary>
    private static string ImpConnectToManaged(string impConnect)
    {
        var s = impConnect.Trim();
        int at = s.LastIndexOf('@');
        if (at < 0)
            throw new FormatException(
                "DBA 접속 문자열에 '@' 가 없어 접속 대상을 알 수 없습니다. " +
                "형식: user/암호@host:port/service (예: system/pw@localhost:1522/NAIMS12)");
        string userPwd = s[..at];
        string dataSource = s[(at + 1)..];
        if (dataSource.Length == 0)
            throw new FormatException("'@' 뒤의 접속 대상(host:port/service)이 비어 있습니다.");

        int slash = userPwd.IndexOf('/');
        if (slash <= 0 || slash == userPwd.Length - 1)
            throw new FormatException(
                "사용자/암호를 분리할 수 없습니다(빈 사용자명 또는 빈 암호). " +
                "형식: user/암호@host:port/service — 암호가 비면 imp/impdp 가 대화형으로 암호를 물어 멈춥니다.");
        string user = userPwd[..slash];
        string pwd = userPwd[(slash + 1)..];

        return $"User Id={QuoteConnValue(user)};Password={QuoteConnValue(pwd)};Data Source={QuoteConnValue(dataSource)};";
    }

    /// <summary>접속문자열 값 인용 — 내부 큰따옴표는 두 번 써서 이스케이프(관리형 드라이버 규약).</summary>
    private static string QuoteConnValue(string v) => "\"" + v.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// [찾기:parfile] imp/impdp 접속정보(userid=…)를 담은 임시 parfile 을 만든다.
    /// 명령줄 인자 대신 이 파일을 parfile= 로 넘기면
    ///   ① 작업관리자/프로세스 목록에 암호가 평문 노출되지 않고
    ///   ② 암호의 특수문자('@'/';' 등)로 인한 셸/인자 파싱 깨짐이 없다.
    /// (userid 문자열 자체의 Oracle 해석은 동일 — 암호에 @ 가 있으면 user/"p@ss"@svc 처럼 인용해 입력.)
    /// 호출부가 finally 에서 <see cref="TryDeleteParfile"/> 로 반드시 삭제한다.
    /// BOM 없이 기록 — 접속정보는 ASCII 전제(비ASCII 암호는 UTF-8 로 적히므로 환경에 따라 실패할 수 있음).
    /// </summary>
    private static string WriteUseridParfile(string dbaConnect)
    {
        var path = Path.Combine(Path.GetTempPath(), "mig_imp_" + Guid.NewGuid().ToString("N") + ".par");
        File.WriteAllText(path, "userid=" + dbaConnect.Trim() + Environment.NewLine, new UTF8Encoding(false));
        return path;
    }

    /// <summary>임시 parfile 삭제(암호가 든 파일이므로 사용 즉시 지운다). 실패해도 복구 흐름은 막지 않는다.</summary>
    private static void TryDeleteParfile(string path, Action<string> log)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { log($"!! 임시 parfile 삭제 실패(수동 삭제 요망): {path} — {ex.Message}"); }
    }

    /// <summary>
    /// [찾기:식별자검증] Oracle 식별자(스키마/테이블명)에서 안전한 문자만 남긴다(SQL 인젝션 방어).
    /// all_tables 에서 온 이름은 이미 신뢰 가능하지만, 인라인 DDL 이므로 방어적으로 필터한다.
    /// </summary>
    private static string SanitizeIdentifier(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw.Trim())
            if (char.IsLetterOrDigit(c) || c == '_' || c == '$' || c == '#') sb.Append(c);
        return sb.ToString();
    }

    /// <summary>
    /// [찾기:프로세스실행] 외부 실행파일을 돌리고 표준출력/오류를 줄 단위로 로그 콜백에 흘려보낸다.
    /// 취소 시 프로세스를 강제 종료한다. 종료 코드를 반환한다.
    /// Oracle 콘솔 도구는 Windows OEM 코드페이지(한국어=949)로 출력하므로 그 인코딩으로 읽는다.
    /// </summary>
    private static async Task<int> RunProcAsync(
        string exe, string args, string workDir, Action<string> log, CancellationToken ct)
    {
        Encoding outEnc;
        try
        {
            Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            outEnc = Encoding.GetEncoding(949);
        }
        catch { outEnc = Encoding.UTF8; }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            WorkingDirectory = workDir,
            RedirectStandardInput = true,   // [찾기:행업차단] 아래에서 즉시 닫아 대화형 암호 프롬프트 무한대기를 막는다
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = outEnc,
            StandardErrorEncoding = outEnc,
        };

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) log(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) log(e.Data); };

        proc.Start();
        // [찾기:행업차단] imp/impdp 는 접속정보가 불완전하면 "Password:" 를 물으며 stdin 을 기다린다.
        // stdin 을 즉시 닫아(EOF) 프롬프트가 즉시 실패로 떨어지게 해 무한 행업을 차단한다.
        try { proc.StandardInput.Close(); } catch { /* 이미 종료됐으면 무시 */ }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using (ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* 이미 종료됨 */ }
        }))
        {
            await proc.WaitForExitAsync(ct);
        }
        // .NET 문서화된 동작: WaitForExitAsync/타임아웃 오버로드는 리다이렉트 출력 드레인을 보장하지 않는다.
        // 인자 없는 WaitForExit() 를 한 번 더 호출해야 OutputDataReceived 로 남은 출력이 전부 흘러나온다.
        proc.WaitForExit();
        return proc.ExitCode;
    }
}
