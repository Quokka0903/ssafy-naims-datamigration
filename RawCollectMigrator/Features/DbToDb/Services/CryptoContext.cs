using System.Data.Common;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// ════════════════════════════════════════════════════════════════════════════
//  [가이드:복호화] [가이드:암호화] [GUIDE:DECRYPT] [GUIDE:ENCRYPT] [찾기:이름복호] [찾기:CRYPTO]
//  ▣ 이 파일 = 이름컬럼(암호화) 복호화 두뇌. "이름이 왜 못 읽히나/깨지나"는 여기부터.
//    · 소스=MsSQL : 대칭키 OPEN SYMMETRIC KEY + DECRYPTBYKEY  (상수 SymmetricKeyName / CertificateName)
//    · 소스=Oracle: SELECT 식에 복호 인라인. 자동추출 DiscoverOracleCryptoAsync() 가
//                   all_objects 후보 + 여러 템플릿을 표본에 적용→판독점수(ReadabilityScore)로 최고식 채택.
//                   채택 예: CRYPTO.DECRYPT(UTL_RAW.CAST_TO_VARCHAR2({col}))   (12c 레거시 DES 키 'hellios#')
//    · ★ 함정: 이름컬럼이 RAW(200) 이면 반드시 UTL_RAW.CAST_TO_VARCHAR2 로 감싼 뒤 CRYPTO.DECRYPT.
//             RAW 를 직접 넘기면 암묵 RAW→HEX 문자열 변환으로 복호가 깨지거나 ORA-28232(8배수 위반).
//    · 대상 컬럼 : OracleEncryptedKeys / EncryptedColumns (CLASSES/VESSEL_DATA/ACTIVE_SONAR/TRANSIENT 이름 3종)
//    · 적용 지점 : SelectExpression()·DecryptExpressionOnly() ← 이관 SELECT 시 컬럼식 생성(여기서 복호가 걸린다)
//    · 키 개폐   : OpenKeyAsync()/CloseKeyAsync() (MsSQL 전용, Oracle 은 인라인이라 개폐 없음)
//  ▶ UI [Oracle 암호화 추출] 버튼 = DiscoverOracleCryptoAsync 호출. 헤드리스는 이 메서드를 직접 호출해야 복호가 걸린다.
// ════════════════════════════════════════════════════════════════════════════

/// <summary>
/// 구 NAIMS 의 ENCRYPTBYKEY 컬럼 복호화 추상화 계층.
///
/// 레거시 구조 (Old_DB_Script.sql / Library_DBInterface 실측):
///   Database Master Key
///     └ CERTIFICATE     certificate_manager
///         └ SYMMETRIC KEY symmetric_key_AASManager   (key_guid = ExpectedKeyGuid)
///
///   EXEC Open_Symmetric_Key                       -- OPEN SYMMETRIC KEY ... DECRYPTION BY CERTIFICATE ...
///   SELECT RTRIM([dbo].[FN_Decryption](CLASS_NAME)) FROM CLASSES
///
/// ★ 정정(2026-08-07 실측): 사본 DB(192.168.111.39/NAIMS)에도 대칭키(symmetric_key_AASManager,
/// key_guid E2B93F00-8C4D-4A32-9822-2A27060FA4C8, AES_256)·인증서(certificate_manager)·
/// FN_Decryption 이 "모두 존재"한다. 앞선 "없다"는 판단은 오판이었다 — db_datareader 계정(NaimsMig)이
/// 메타데이터 가시성 때문에 sys.symmetric_keys 를 0건으로 봤을 뿐이고, OPEN SYMMETRIC KEY + DECRYPTBYKEY
/// 는 그 계정으로도 정상 복호된다(실명 복호 검증 완료). 권한 부족 시 GrantScript() 참조.
/// </summary>
public sealed partial class CryptoContext
{
    public const string SymmetricKeyName = "symmetric_key_AASManager";
    public const string CertificateName = "certificate_manager";

    /// <summary>암호문 앞 16바이트에서 관측된 키 GUID. 이 값이면 우리 데이터를 풀 수 있는 키다.</summary>
    public const string ExpectedKeyGuid = "e2b93f00-8c4d-4a32-9822-2a27060fa4c8";

    /// <summary>
    /// ENCRYPTBYKEY 로 저장된 varbinary 컬럼 목록 (2026-07-22 실측).
    /// Required = true 인 것은 타겟이 평문 varchar 라 복호화 없이는 이관 불가.
    /// OPERATOR / PASSWORD / ONA_* 는 이관 대상이 아니므로 Required = false.
    /// </summary>
    public static readonly IReadOnlyList<EncryptedColumn> EncryptedColumns = new List<EncryptedColumn>
    {
        new("CLASSES",      "CLASS_NAME",          100, true),
        new("CLASSES",      "CLASS_NAME_K",        100, true),
        new("CLASSES",      "CLASS_NAME_ISUS90",   100, true),
        new("VESSEL_DATA",  "VESSEL_NAME",         100, true),
        new("VESSEL_DATA",  "VESSEL_NAME_K",       100, true),
        new("VESSEL_DATA",  "VESSEL_NAME_ISUS90",  100, true),
        new("ACTIVE_SONAR", "SONAR_NAME",          100, true),
        new("ACTIVE_SONAR", "SONAR_NAME_ISUS90",   100, true),
        new("TRANSIENT",    "TR_NAME",              50, true),
        // ── 이관 대상 아님 (참고용으로만 등록) ──
        new("ONA_209",      "VESSEL_NAME",         100, false),
        new("ONA_214",      "VESSEL_NAME",         100, false),
        new("OPERATOR",     "OPERATOR_NAME",       100, false),
        new("OPERATOR",     "OPERATOR_ID_STR",     100, false),
        new("OPERATOR",     "OPERATOR_PASSWORD",   100, false),
        new("PASSWORD",     "USER_ID",             100, false),
        new("PASSWORD",     "USER_PASSWORD",       100, false),
        new("PASSWORD",     "USER_NAME",           100, false),
    };

    private static readonly HashSet<string> EncryptedKeys =
        new(EncryptedColumns.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);

    // [NAIMS-ISSUE:CRYPTO-COLUMN-SCOPE] 소스별 암호화 컬럼 목록
    /// <summary>
    /// Oracle 소스에서 암호화된 이름 컬럼.
    /// 2026-08-06 레거시 소스 실측(USPASK_CDMU: TableManager_Classes/VesselData/ActiveSonar/TREvent.cpp)으로
    /// 확정 — 현장 Oracle 은 이름 컬럼을 스키마 패키지 CRYPTO 로 암복호화한다:
    ///   쓰기: INSERT ... CRYPTO.ENCRYPT(?)     읽기: SELECT CRYPTO.DECRYPT(col)
    ///   (CRYPTO.ENCRYPT 는 DBMS_OBFUSCATION_TOOLKIT DES · 키 'hellios' 를 감싼 것)
    /// 암호화 범위는 MsSQL 과 동일하게 CLASSES / VESSEL_DATA / ACTIVE_SONAR / TRANSIENT 전량이다.
    ///   (기존 "ACTIVE_SONAR / TRANSIENT 는 Oracle 에선 평문" 주석은 DDL 덤프 오판독이라 정정)
    /// 로컬 XE 오프라인 덤프는 RAW 평문일 수 있으나, 복호화 식은 DiscoverOracleCryptoAsync 가
    /// 결과 판독성으로 CRYPTO.DECRYPT / RAW_TO_CHAR 중 맞는 쪽을 자동 선택하므로 두 환경 모두 대응된다.
    /// </summary>
    private static readonly HashSet<string> OracleEncryptedKeys =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CLASSES.CLASS_NAME", "CLASSES.CLASS_NAME_K", "CLASSES.CLASS_NAME_ISUS90",
            "VESSEL_DATA.VESSEL_NAME", "VESSEL_DATA.VESSEL_NAME_K", "VESSEL_DATA.VESSEL_NAME_ISUS90",
            "ACTIVE_SONAR.SONAR_NAME", "ACTIVE_SONAR.SONAR_NAME_ISUS90",
            "TRANSIENT.TR_NAME",
            // DATASET.DET_VESSEL 도 CRYPTO 암호화이나 0건·이관 제외 대상이라 등록하지 않음.
        };

    public DecryptMode Mode { get; private set; } = DecryptMode.Unknown;

    // [NAIMS-ISSUE:ORACLE-DECRYPT-TEMPLATE] 세션 정적 복호화식(재기동 시 재추출 필요)
    /// <summary>
    /// 현장 Oracle 에서 발견한 복호화 식 템플릿. "{col}" 자리에 암호화 컬럼이 치환된다.
    /// 예: "DES_DECRYPT({col})" 또는 "UTL_RAW.CAST_TO_VARCHAR2(SCHEMA.PKG.DECRYPT({col}))".
    /// 세션 정적 — [Oracle 암호화 추출] 버튼이 설정하면 이후 모든 실행이 사용한다. null = 미발견(차단).
    /// </summary>
    public static string? OracleDecryptTemplate { get; set; }

    /// <summary>진단 메시지 (UI 전시용).</summary>
    public string Diagnosis { get; private set; } = "미확인";

    /// <summary>키가 실제로 존재하고 복호화가 검증되었는지.</summary>
    public bool CanDecrypt => Mode == DecryptMode.SymmetricKey;

    // [NAIMS-ISSUE:USE-DECRYPTION] 복호화 불러오기 ON/OFF [찾기:복호토글]
    /// <summary>
    /// 복호화 사용 여부. false 면 ProbeAsync 는 탐색을 건너뛰고, SelectExpression/DecryptExpressionOnly 는
    /// 암호화 컬럼이라도 복호식으로 감싸지 않고 <b>원문 컬럼 그대로</b> 돌려준다.
    /// (이미 평문으로 dump 된 소스처럼 CRYPTO 를 찾을 수 없거나 적용하면 안 되는 경우)
    /// </summary>
    public bool DecryptionEnabled { get; set; } = true;

    /// <summary>ExternalMap 모드에서 사용하는 "테이블.컬럼" → (소스PK → 평문) 사전.</summary>
    private readonly Dictionary<string, Dictionary<long, string>> _externalMap =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>현재 소스 종류. ProbeAsync 가 설정한다.</summary>
    public DbProviderKind SourceKind { get; private set; } = DbProviderKind.MsSql;

    public static bool IsEncrypted(DbProviderKind kind, string table, string column) =>
        kind == DbProviderKind.Oracle
            ? OracleEncryptedKeys.Contains($"{table}.{column}")
            : EncryptedKeys.Contains($"{table}.{column}");

    public bool IsEncrypted(string table, string column) => IsEncrypted(SourceKind, table, column);

    /// <summary>해당 테이블에 복호화가 반드시 필요한 컬럼이 있는지.</summary>
    public static bool RequiresDecryption(DbProviderKind kind, string table) =>
        kind == DbProviderKind.Oracle
            ? OracleEncryptedKeys.Any(k => k.StartsWith(table + ".", StringComparison.OrdinalIgnoreCase))
            : EncryptedColumns.Any(c => c.Required &&
                  string.Equals(c.Table, table, StringComparison.OrdinalIgnoreCase));

    /// <summary>MsSQL 기준(기본). 소스 종류별 판정은 오버로드를 쓴다.</summary>
    public static bool RequiresDecryption(string table) =>
        RequiresDecryption(DbProviderKind.MsSql, table);

    // ─────────────────────────────────────────────────────────────
    //  1) 능력 판정
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// 소스 DB에 대칭키가 살아 있는지 확인하고, 실제로 한 건 복호화해 검증한다.
    /// 인증서를 복원하면 이 메서드가 자동으로 SymmetricKey 를 반환한다.
    /// </summary>
    public async Task<DecryptMode> ProbeAsync(
        DbProviderKind kind, DbConnectionMode mode, string sourceConnStr, CancellationToken ct = default)
    {
        SourceKind = kind;

        // [찾기:복호토글] 복호화 비활성이면 어떤 소스든 탐색 없이 통과 — 이름 컬럼을 원문 그대로 이관.
        if (!DecryptionEnabled)
        {
            Mode = DecryptMode.Blocked;   // CanDecrypt=false 지만, NeedsDecryption 이 false 라 차단되지 않는다.
            Diagnosis = "복호화 비활성 — 이름 컬럼을 원문(평문 가정) 그대로 이관.";
            return Mode;
        }

        if (kind == DbProviderKind.Oracle)
        {
            // Oracle 은 CLASSES / VESSEL_DATA 의 이름이 RAW 로 앱단 암호화돼 있다
            // (알고리즘 DES, 키 'hellios#' = RPAD('hellios',8,'#') — CryptIT/오라클암호화.txt 실측·검증
            //  벡터 'A201'→F45F4284A4E23E62. 과거 'AcousticAnalysisSystem' 주석은 오판이라 정정).
            // 복호화 함수/식은 현장 Oracle 에서 [Oracle 암호화 추출] 버튼으로 발견해 OracleDecryptTemplate 에 담는다.
            if (!string.IsNullOrWhiteSpace(OracleDecryptTemplate))
            {
                // 발견된 식이 실제로 평문을 돌려주는지 표본으로 검증한다.
                Mode = await ValidateOracleTemplateAsync(sourceConnStr, mode, ct)
                    ? DecryptMode.SymmetricKey : DecryptMode.Blocked;
                Diagnosis = Mode == DecryptMode.SymmetricKey
                    ? $"Oracle 복호화 식 적용됨: {OracleDecryptTemplate}"
                    : $"Oracle 복호화 식 검증 실패: {OracleDecryptTemplate} — [Oracle 암호화 추출] 재실행 필요";
                return Mode;
            }

            Mode = DecryptMode.Blocked;
            Diagnosis =
                "Oracle 소스: CLASSES / VESSEL_DATA / ACTIVE_SONAR / TRANSIENT 의 이름이 " +
                "RAW(200) 으로 암호화됨(패키지 CRYPTO · DES · 키 'hellios#'). " +
                "[Oracle 암호화 추출] 버튼으로 현장에서 복호화 함수를 찾아 적용하세요.";
            return Mode;
        }

        try
        {
            // MsSQL 소스도 ODBC/다이렉트 접속 방식을 그대로 따른다. 복호화 검증에 쓰는
            // T-SQL(sys.* 조회·OPEN SYMMETRIC KEY·DECRYPTBYKEY)은 ODBC 로도 동작하되,
            // 명명 파라미터(@n)는 ODBC 에서 위치 기반 '?' 로 바뀌어야 한다.
            string nMark = DbProvider.ParamMarker(DbProviderKind.MsSql, mode, "n");
            await using var cn = DbProvider.CreateConnection(DbProviderKind.MsSql, mode, sourceConnStr);
            await cn.OpenAsync(ct);

            // ① 대칭키 존재 확인
            var keyGuid = await ScalarAsync(cn,
                $"SELECT CONVERT(varchar(64), key_guid) FROM sys.symmetric_keys WHERE name = {nMark}",
                (nMark, SymmetricKeyName), ct) as string;

            if (string.IsNullOrEmpty(keyGuid))
            {
                // sys.symmetric_keys 는 메타데이터 가시성 규칙을 따른다.
                // 키가 실제로 없을 수도 있지만, 접속 계정에 VIEW DEFINITION 이 없어
                // "0건"으로 보이는 경우가 훨씬 흔하다(2026-07-22 NaimsMig 실측).
                Mode = DecryptMode.Blocked;
                Diagnosis =
                    $"대칭키 '{SymmetricKeyName}' 가 보이지 않는다. 접속 계정에 권한이 없거나 키가 없다. " +
                    "먼저 sysadmin 으로 GrantScript() 를 실행해 권한을 부여할 것.";
                return Mode;
            }

            if (!string.Equals(keyGuid, ExpectedKeyGuid, StringComparison.OrdinalIgnoreCase))
            {
                Mode = DecryptMode.Blocked;
                Diagnosis =
                    $"대칭키는 있으나 key_guid 불일치. 기대 {ExpectedKeyGuid}, 실제 {keyGuid}. " +
                    "암호문이 다른 키로 만들어졌으므로 복호화되지 않는다.";
                return Mode;
            }

            // ② 인증서 존재 확인
            var certOk = await ScalarAsync(cn,
                $"SELECT 1 FROM sys.certificates WHERE name = {nMark}", (nMark, CertificateName), ct) != null;
            if (!certOk)
            {
                Mode = DecryptMode.Blocked;
                Diagnosis = $"인증서 '{CertificateName}' 없음 — 대칭키를 열 수 없다.";
                return Mode;
            }

            // ③ 실제 복호화 검증 — 여기까지 통과해야 진짜 사용 가능.
            //    이 시점의 Mode 는 아직 Unknown 이므로 Mode 를 보는 OpenKeyAsync 를 쓰면
            //    키가 열리지 않아 검증이 영원히 실패한다. 무조건 여는 쪽을 직접 호출한다.
            await OpenKeyCoreAsync(cn, ct);
            var sample = await ScalarAsync(cn,
                "SELECT TOP 1 CONVERT(varchar(300), DECRYPTBYKEY(CLASS_NAME)) FROM CLASSES WHERE CLASS_NAME IS NOT NULL",
                null, ct) as string;
            await CloseKeyCoreAsync(cn, ct);

            if (string.IsNullOrWhiteSpace(sample))
            {
                Mode = DecryptMode.Blocked;
                Diagnosis = "키를 열었으나 DECRYPTBYKEY 가 NULL 반환 — 키가 암호문과 짝이 맞지 않는다.";
                return Mode;
            }

            Mode = DecryptMode.SymmetricKey;
            Diagnosis = $"복호화 검증 성공. 표본: \"{Trunc(sample, 40)}\"";
            return Mode;
        }
        catch (OperationCanceledException) { throw; }   // 취소를 "복호화 불가"로 오진하지 않는다
        catch (Exception ex)
        {
            Mode = DecryptMode.Blocked;
            Diagnosis = "키 확인 중 오류: " + ex.Message;
            return Mode;
        }
    }

    /// <summary>키 없이 진행할 대체 수단을 지정한다(사용자 선택).</summary>
    public void UseFallback(DecryptMode fallback, string reason = "")
    {
        if (fallback is not (DecryptMode.ExternalMap or DecryptMode.Placeholder))
            throw new ArgumentException("대체 모드는 ExternalMap 또는 Placeholder 만 가능하다.", nameof(fallback));
        Mode = fallback;
        Diagnosis = fallback == DecryptMode.ExternalMap
            ? "외부 이름표 사용 " + reason
            : "임시값(UNKNOWN_*) 사용 — 이름은 나중에 보정해야 함. " + reason;
    }

    private static void AddParam(System.Data.Common.DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name; p.Value = value; cmd.Parameters.Add(p);
    }

    // ─────────────────────────────────────────────────────────────
    //  2) 키 개폐
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// SELECT 전에 호출. 대칭키는 세션(연결) 단위로 열리므로
    /// 같은 연결에서 조회를 마칠 때까지 열어 둔다.
    /// </summary>
    public async Task OpenKeyAsync(DbConnection cn, CancellationToken ct = default)
    {
        // OPEN SYMMETRIC KEY 는 MsSQL 전용 T-SQL 이다. Oracle 소스는 복호화/캐스팅을
        // SELECT 식(OracleDecryptTemplate)에 인라인으로 넣으므로 세션 키 개폐가 없다.
        // (가드 없이 Oracle 연결에 실행하면 ORA-00900 이 난다.)
        if (SourceKind == DbProviderKind.Oracle) return;
        if (Mode != DecryptMode.SymmetricKey) return;
        await OpenKeyCoreAsync(cn, ct);
    }

    public async Task CloseKeyAsync(DbConnection cn, CancellationToken ct = default)
    {
        if (SourceKind == DbProviderKind.Oracle) return;
        if (Mode != DecryptMode.SymmetricKey) return;
        await CloseKeyCoreAsync(cn, ct);
    }

    /// <summary>Mode 와 무관하게 키를 연다. 능력 판정(ProbeAsync) 중에는 이쪽을 써야 한다.</summary>
    private static async Task OpenKeyCoreAsync(DbConnection cn, CancellationToken ct) =>
        await ExecAsync(cn,
            $"OPEN SYMMETRIC KEY {SymmetricKeyName} DECRYPTION BY CERTIFICATE {CertificateName};", ct);

    private static async Task CloseKeyCoreAsync(DbConnection cn, CancellationToken ct)
    {
        try { await ExecAsync(cn, $"CLOSE SYMMETRIC KEY {SymmetricKeyName};", ct); }
        catch (OperationCanceledException) { throw; }
        catch { /* 이미 닫혔거나 연결이 끊긴 경우 무시 */ }
    }

    // ─────────────────────────────────────────────────────────────
    //  4) 외부 이름표 주입 (대안 A)
    // ─────────────────────────────────────────────────────────────

    /// <summary>
    /// "소스PK,평문이름" 형식 CSV 를 읽어 특정 컬럼의 이름표로 등록한다.
    /// 레거시 클라이언트 화면에서 뽑아낸 목록을 그대로 쓸 수 있게 CP949/UTF-8 둘 다 허용.
    /// </summary>
    public int LoadExternalMap(string table, string column, string csvPath)
    {
        var map = new Dictionary<long, string>();
        foreach (var line in File.ReadAllLines(csvPath, DetectEncoding(csvPath)))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            int comma = t.IndexOf(',');
            if (comma <= 0) continue;
            if (!long.TryParse(t[..comma].Trim(), out var id)) continue;   // 헤더행은 자동 무시
            map[id] = t[(comma + 1)..].Trim().Trim('"');
        }
        _externalMap[$"{table}.{column}"] = map;
        return map.Count;
    }

    private static Encoding DetectEncoding(string path)
    {
        // BOM 판별에는 앞 몇 바이트면 충분 — ReadAllBytes(파일 전체 적재)는 대용량 CSV 에서 낭비라 앞 4바이트만 읽는다.
        var head = new byte[4];
        int n;
        using (var fs = File.OpenRead(path))
            n = fs.Read(head, 0, head.Length);
        if (n >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
            return Encoding.UTF8;
        try { return Encoding.GetEncoding(949); } catch { return Encoding.UTF8; }
    }

    // ── helpers ──
    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    private static async Task ExecAsync(DbConnection cn, string sql, CancellationToken ct)
    {
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<object?> ScalarAsync(
        DbConnection cn, string sql, (string, object)? param, CancellationToken ct)
    {
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = sql;
        if (param is { } p)
        {
            var dp = cmd.CreateParameter();
            dp.ParameterName = p.Item1;
            dp.Value = p.Item2;
            cmd.Parameters.Add(dp);
        }
        var v = await cmd.ExecuteScalarAsync(ct);
        return v == DBNull.Value ? null : v;
    }
}
