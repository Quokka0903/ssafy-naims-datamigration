using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Services;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>DB → DB 이관 실행 옵션.</summary>
public sealed class DbToDbOptions
{
    public DbProviderKind SourceKind { get; init; } = DbProviderKind.MsSql;

    // [NAIMS-ISSUE:CONN-MODE] 소스 접속 방식 — 폐쇄망 현행 ODBC 가 기본. 타겟(NAIMS2)은 항상 SqlClient 다이렉트.
    /// <summary>소스 접속 방식(ODBC 기본 / 다이렉트). 타겟은 항상 다이렉트다.</summary>
    public DbConnectionMode SourceMode { get; init; } = DbConnectionMode.Odbc;

    public string SourceConnStr { get; init; } = "";
    public string TargetConnStr { get; init; } = DbProvider.DefaultTarget;

    /// <summary>실행 방식. 기본은 계획만 세우는 DryRun.</summary>
    public RunMode Mode { get; init; } = RunMode.DryRun;

    public bool IsDryRun => Mode == RunMode.DryRun;
    public bool Writes => Mode != RunMode.DryRun;   // Trial·Commit 은 실제 INSERT

    // [NAIMS-ISSUE:EXCLUDE-CATEGORY] 배포관리·변경이력 제외
    /// <summary>이관에서 제외할 분류. 기본: 배포관리·변경이력 (사용자 지시).</summary>
    public IReadOnlySet<string> ExcludeCategories { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "배포관리", "변경이력" };

    /// <summary>0 이면 전체. 시험용으로 테이블당 행 수 제한.</summary>
    public int MaxRowsPerTable { get; init; }

    // [NAIMS-ISSUE:USE-DECRYPTION] 복호화 불러오기 ON/OFF [찾기:복호토글]
    /// <summary>
    /// 이름 컬럼 복호화 사용 여부. 기본 true(현장 암호문 → CRYPTO 로 복호).
    /// false 로 두면 복호화를 아예 시도하지 않고 이름 컬럼을 <b>원문 그대로</b> 이관한다.
    /// (이미 복호화된 상태로 dump 된 소스처럼, CRYPTO 를 찾을 수 없거나 찾으면 안 되는 경우)
    /// </summary>
    public bool UseDecryption { get; init; } = true;

    // [NAIMS-ISSUE:CLASS-FILTER] 함정급 서브트리 부분 이관
    /// <summary>
    /// CLASS(함정급) 범위 필터. 비어 있으면 전체 이관.
    /// 설정 시: 선택 CLASS 서브트리(VESSEL·SIGNATURES·… ) + 참조 공유데이터(국가·무장·소나)만 이관.
    /// </summary>
    public IReadOnlyCollection<long> ClassFilter { get; init; } = Array.Empty<long>();

    // [NAIMS-ISSUE:FORCE-REIMPORT] 멱등 우회 강제 재삽입(UI 미노출)
    /// <summary>
    /// 강제 재삽입 대상 소스 테이블. 여기 든 테이블은 멱등(자연키 재사용·부모단위 스킵·복합키 dedup)을
    /// 무시하고 항상 INSERT 한다. 특정 서브트리(예: 협대역 시그니처·NB·링크)를 삭제 후 재구축할 때 쓴다.
    /// 부모(CLASSES/VESSEL_DATA)는 여기 두지 않아야 기존 부모를 재사용해 그 아래로 재삽입된다.
    /// </summary>
    public IReadOnlySet<string> ForceReimportTables { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // [NAIMS-ISSUE:REBUILD-VS-KEY] 전량 재구축 — 멱등을 '키 대조'가 아니라 '지우고 다시'로 푼다.
    //
    //   왜 필요한가. 재실행 중복 방지를 자연키 대조로만 풀면, 키가 없는 테이블(SIGNATURES 등)에서
    //   막힌다. 부모를 재사용 처리해도 그 타겟 RECORD_ID 를 되찾을 수 없어 자식이 통째로 빠진다
    //   (실측: HARMONICS 56 + SIG_SNIPPET 22 유실). 없는 키를 만들어 낼 수는 없다.
    //
    //   그런데 이 도구의 실제 쓰임은 "신규 구축 1회 전량 이관"이다. 그러면 답은 간단하다 —
    //   대상 테이블을 비우고 처음부터 넣으면 부모 INSERT 로 RECORD_ID 가 생기고 자식이 그대로 받는다.
    //   키가 아예 필요 없고, 결과가 항상 결정적이다. 부분 보충이 필요한 경우에만 멱등 모드를 쓴다.
    //
    //   지우는 범위는 <b>이관 계획에 있는 STD_* 타겟 테이블뿐</b>이다. 그 외는 건드리지 않는다.
    /// <summary>true 면 대상 타겟 테이블을 FK 역순으로 비운 뒤 전량 INSERT 한다(멱등 대조 없음).</summary>
    public bool RebuildTargets { get; init; }

    // [NAIMS-ISSUE:EMPTY-ON-MISSING] 참조 파일이 없어도 행을 넣을지(사용자 결정).
    //   켜면 blob 은 빈 byte[], 그 파일에서 파생되던 NOT NULL 컬럼은 0/기본값으로 적재한다.
    //   행이 사라지는 것보다 "행은 있고 자료만 빈" 상태가 관계 보존에 유리하다는 판단이다
    //   (자식·링크가 부모를 잃고 연쇄로 빠지는 것을 막는다).
    /// <summary>참조 파일 부재 시 그 행을 스킵하지 않고 빈 blob 으로 적재한다.</summary>
    public bool EmptyOnMissingFile { get; init; } = true;

    // [NAIMS-ISSUE:CHAR-PADDING] 이관 직후 자체 검증 — 정규화 누락 필드가 다시 생기는 것을 막는 장치.
    //   규칙을 코드에 적어 두는 것만으로는 부족하다. 소스 읽기 경로가 하나 늘거나(새 리더),
    //   문자열을 만들어 내는 규칙이 하나 늘면 정규화를 지나치지 않는 값이 생길 수 있고,
    //   그때 증상은 <b>화면 정렬이 미묘하게 틀어지는 것</b>뿐이라 몇 달 뒤에나 발견된다.
    //   그래서 이관이 끝나는 자리에서 기계가 직접 확인하고, 1건이라도 걸리면 커밋하지 않는다.
    /// <summary>이관 종료 직전 문자열 패딩 오염을 자체 검증한다(기본 켬). 1건이라도 걸리면 실패·롤백.</summary>
    public bool VerifyStringPadding { get; init; } = true;

    // [NAIMS-ISSUE:MANUAL-FK] 레거시에는 부모를 못 찾는 행이 있다 —
    //   FK 가 0("참조 없음" 센티넬)이거나, 부모가 지워졌는데 자식만 남은 경우다.
    //   실측: CHARACTERISTICS 8행이 VESSEL_ID=0 인데 42개 컬럼이 전부 채워져 있었다.
    //   버리면 실제 음향 특성 자료가 사라지고, "미상" 부모 행을 지어내면 타겟에 없던 데이터가 생긴다.
    //   둘 다 나쁘므로 세 번째 길을 둔다 — <b>사람이 이관 전에 붙일 부모를 직접 고른다.</b>
    //   기계가 알 수 없는 것을 아는 사람이 정하고, 그 결정을 파일로 남겨 재실행에도 이어지게 한다.
    /// <summary>수동 FK 지정: "소스테이블|소스PK|FK소스컬럼" → 타겟 부모 RECORD_ID (0 이면 '스킵' 확정).</summary>
    public IReadOnlyDictionary<string, long> ManualFkMap { get; init; } =
        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

    /// <summary>수동 FK 지정표의 키를 만든다.</summary>
    // [찾기:충돌해결] [NAIMS-ISSUE:IDEMPOTENT-CONFLICT]
    /// <summary>
    /// 멱등 재실행에서 <b>타겟에 이미 부합하는 행이 있을 때</b> 무엇을 할지.
    ///
    /// 지금까지는 무조건 '유지'(재사용) 였다. 그건 안전하지만 <b>소스가 고쳐진 경우를 영영 못 반영</b>한다 —
    /// 레거시에서 값을 바로잡아도 재이관하면 옛 값이 그대로 남는다. 반대로 무조건 덮어쓰면
    /// 타겟에서 손본 내용이 조용히 지워진다. 어느 쪽도 도구가 정할 일이 아니다.
    /// 그래서 리허설에서 충돌을 <b>미리 드러내고</b>, 실제 이관 전에 사람이 정하게 한다.
    /// </summary>
    public sealed record ConflictDecision(string Action, IReadOnlyDictionary<string, string>? Values = null)
    {
        /// <summary>타겟을 그대로 둔다 — 기본. 지금까지의 동작과 같다.</summary>
        public const string Keep = "keep";
        /// <summary>소스 값으로 타겟을 갱신한다.</summary>
        public const string Overwrite = "overwrite";
        /// <summary>사람이 적어 넣은 값으로 갱신한다.</summary>
        public const string NewValue = "value";
    }

    /// <summary>"소스표|소스PK" → 결정. 비어 있으면 전부 '유지'(종전 동작).</summary>
    public IReadOnlyDictionary<string, ConflictDecision> ConflictDecisions { get; init; } =
        new Dictionary<string, ConflictDecision>(StringComparer.OrdinalIgnoreCase);

    /// <summary>동일 특징값 프레임의 사용자 판정. 지정이 없거나 소스 지문이 바뀌면 미결이다.</summary>
    public IReadOnlyDictionary<string, FrameDuplicateDecision> FrameDuplicateDecisions { get; init; } =
        new Dictionary<string, FrameDuplicateDecision>(StringComparer.OrdinalIgnoreCase);

    public static string ConflictKey(string sourceTable, long sourcePk) => $"{sourceTable}|{sourcePk}";

    // [찾기:파일부재해결] [NAIMS-ISSUE:MISSING-FILE-DECISION]
    /// <summary>
    /// 참조 파일이 없을 때 <b>그 파일에 대해 사람이 내린 결정</b>. 키는 파일명(대소문자 무시).
    ///
    /// 왜 도구가 정하지 않나 — "파일이 없다" 의 뜻은 자료마다 다르다.
    /// 아직 안 받아온 파일이면 빈 값으로 싣고 나중에 채우는 게 맞고,
    /// 애초에 폐기된 자료면 그 행은 버리는 게 맞다. 둘을 도구가 구별할 방법은 없다.
    /// 그래서 <b>리허설 때 사람이 정하게</b> 하고, 정하지 않으면 종전대로 빈 값으로 싣는다.
    ///
    /// 왜 행이 아니라 파일 단위인가 — 사람은 "이 파일이 없다" 로 판단하지 "PK 137번 행" 으로
    /// 판단하지 않는다. 한 파일을 여러 행이 참조하면 결정도 함께 가는 것이 자연스럽다.
    /// </summary>
    public sealed record MissingFileDecision(string Action, string? SubstitutePath = null)
    {
        /// <summary>빈 값으로 적재 — 기본. 지정이 없을 때와 같다.</summary>
        public const string Empty = "empty";
        /// <summary>이 파일을 참조하는 행을 버린다.</summary>
        public const string Discard = "discard";
        /// <summary>사람이 지정한 다른 파일로 대신 싣는다.</summary>
        public const string Substitute = "file";
    }

    /// <summary>파일명 → 결정. 비어 있으면 종전과 똑같이 동작한다.</summary>
    public IReadOnlyDictionary<string, MissingFileDecision> MissingFileActions { get; init; } =
        new Dictionary<string, MissingFileDecision>(StringComparer.OrdinalIgnoreCase);

    public static string ManualFkKey(string sourceTable, long sourcePk, string fkSourceColumn)
        => $"{sourceTable}|{sourcePk}|{fkSourceColumn}";

    // [NAIMS-ISSUE:REBUILD-GUARD] 전량 재구축은 "지우고 넣는" 작업이라 대상을 잘못 고르면 끝이다.
    //   실제로 이 도구의 기본 타겟(NAIMS2)은 신규 솔루션 팀이 함께 쓰는 시험 DB 였고,
    //   재구축을 그대로 실행했으면 남의 시험 데이터를 통째로 날릴 뻔했다(2026-08-19).
    //   그래서 모드를 켜는 것만으로는 부족하고, 지울 DB 이름을 <b>직접 타이핑</b>해서
    //   실제 타겟과 글자 그대로 일치할 때만 삭제가 일어나게 한다.
    //   체크박스는 습관적으로 눌리지만, 이름을 타이핑하려면 대상을 한 번은 읽어야 한다.
    /// <summary>재구축을 허용할 데이터베이스 이름(사용자가 직접 입력). 실제 타겟과 다르면 삭제하지 않는다.</summary>
    public string RebuildConfirmDatabase { get; init; } = "";

    // 시스템 DB 는 어떤 경우에도 거부한다.
    /// <summary>재구축 금지 데이터베이스(대소문자 무시).</summary>
    public static readonly IReadOnlySet<string> ProtectedDatabases =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "master", "msdb", "model", "tempdb" };

    // [NAIMS-ISSUE:REBUILD-GUARD] 위험을 가르는 축은 'DB 이름' 이 아니라 '어느 서버인가' 다.
    //   내 PC 의 시험 DB 를 비우는 것과 현장/공용 서버를 비우는 것은 사고의 크기가 다르다.
    //   이름으로 막으면(예: NAIMS2 금지) 정작 로컬 시험까지 막히면서, 이름만 다른 원격 DB 는
    //   그대로 통과한다 — 보호하려던 것은 못 지키고 쓸 수 있는 것만 막는 셈이다.
    //   그래서 로컬 서버가 아니면 재구축 자체를 거부한다. 현장 이관은 다른 절차로 해야 한다.
    /// <summary>이 서버가 이 PC 자신인지(재구축 허용 조건).</summary>
    public static bool IsLocalServer(string conn)
    {
        // [NAIMS-ISSUE:REBUILD-GUARD-PARSE] 접속문자열은 SqlClient 가 실제로 읽는 방식(같은 키가 또 나오면 마지막 값)으로 읽는다.
        //   ';' 로 쪼개 첫 키를 보면 `Server=localhost;Server=prodsrv` 가 로컬로 통과하는데 실제 접속은 prodsrv 다(2026-12-06 실측).
        //   읽지 못하면 로컬이라 말할 수 없으므로 false.
        if (!TryParseSqlClient(conn, out var parsed)) return false;
        var server = parsed.DataSource.Trim();
        if (server.Length == 0) return false;
        // 인스턴스·포트 표기 제거: "localhost\SQLEXPRESS", "127.0.0.1,1433"
        var host = server.Split('\\')[0].Split(',')[0].Trim();
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        return host is "." or "(local)" or "(localdb)"
            || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host == "127.0.0.1" || host == "::1"
            || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>접속문자열을 SqlClient 규격으로 읽는다. 읽지 못하면 false(재구축 보호는 이때 거부한다).</summary>
    internal static bool TryParseSqlClient(string? conn, out SqlConnectionStringBuilder builder)
    {
        try { builder = new SqlConnectionStringBuilder(conn ?? ""); return true; }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            builder = new SqlConnectionStringBuilder();
            return false;
        }
    }

    /// <summary>접속 문자열에서 데이터베이스 이름을 뽑는다. 못 찾으면 빈 문자열.</summary>
    public static string DatabaseOf(string conn)
    {
        if (TryParseSqlClient(conn, out var parsed)) return parsed.InitialCatalog.Trim();
        // SqlClient 규격이 아닌 문자열(표시용 ODBC 문자열 등)만 예전 방식으로 읽는다. 재구축 판정은 이 경로를 못 탄다(RebuildBlockReason).
        foreach (var part in (conn ?? "").Split(';'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            var k = kv[0].Trim().ToLowerInvariant();
            if (k is "database" or "initial catalog") return kv[1].Trim();
        }
        return "";
    }

    /// <summary>
    /// 두 접속 문자열이 같은 서버의 같은 DB 를 가리키는지. 자격증명·접속 옵션의 차이는 무시한다.
    /// 승인 창이 보여 주는 타겟과 실제로 쓰일 타겟이 다른지 가리는 데 쓴다.
    /// </summary>
    public static bool SameTarget(string? a, string? b) =>
        string.Equals(ServerNameOf(a ?? ""), ServerNameOf(b ?? ""), StringComparison.OrdinalIgnoreCase) &&
        string.Equals(DatabaseOf(a ?? ""), DatabaseOf(b ?? ""), StringComparison.OrdinalIgnoreCase);

    /// <summary>접속 문자열의 서버 표기(로그·안내 문구용).</summary>
    public static string ServerNameOf(string conn)
    {
        if (TryParseSqlClient(conn, out var parsed))
            return parsed.DataSource.Trim().Length > 0 ? parsed.DataSource.Trim() : "(미지정)";
        foreach (var part in (conn ?? "").Split(';'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            var k = kv[0].Trim().ToLowerInvariant();
            if (k is "server" or "data source") return kv[1].Trim();
        }
        return "(미지정)";
    }

    /// <summary>재구축을 실행해도 되는지 판정한다. 막을 이유가 있으면 그 사유를 돌려준다(없으면 null).</summary>
    public string? RebuildBlockReason()
    {
        if (!RebuildTargets) return null;
        // 재구축은 표를 통째로 비우는데, 아래 두 옵션은 소스의 일부만 다시 채운다 — 비운 만큼 못 채워 자료가 사라진다.
        if (ClassFilter.Count > 0)
            return "CLASS 범위 필터와 전량 재구축은 함께 쓸 수 없습니다 — 재구축은 표 전체를 비우지만 이관은 선택한 CLASS 만 다시 채워, " +
                   "선택하지 않은 CLASS 의 행이 사라집니다. 필터를 풀거나 재구축 대신 멱등 보충 모드로 진행하세요.";
        if (MaxRowsPerTable > 0)
            return "표당 행 수 제한과 전량 재구축은 함께 쓸 수 없습니다 — 표를 통째로 비운 뒤 일부 행만 채우게 됩니다. " +
                   "제한을 0(전체)으로 두세요.";
        if (!TryParseSqlClient(TargetConnStr, out _))
            return "타겟 접속 문자열을 SqlClient 규격으로 읽을 수 없어 재구축을 거부합니다 — 서버·DB 를 정확히 알 수 없으면 비우지 않습니다.";
        var db = DatabaseOf(TargetConnStr);
        if (db.Length == 0)
            return "타겟 접속 문자열에서 데이터베이스 이름을 읽을 수 없어 재구축을 거부합니다.";
        if (ProtectedDatabases.Contains(db))
            return $"[{db}] 는 시스템 데이터베이스라 전량 재구축을 거부합니다.";
        if (!IsLocalServer(TargetConnStr))
            return $"[{ServerNameOf(TargetConnStr)}] 는 이 PC 가 아닙니다 — 원격·공용 서버에서는 " +
                   "전량 재구축을 거부합니다. 로컬 이관 시험 DB 를 타겟으로 지정해 검증한 뒤, " +
                   "현장 적용은 멱등 보충 모드로 진행하세요.";
        if (!string.Equals(RebuildConfirmDatabase.Trim(), db, StringComparison.Ordinal))
            return $"재구축 확인 불일치 — 지울 DB 이름을 정확히 입력해야 합니다. " +
                   $"타겟=[{db}] / 입력=[{RebuildConfirmDatabase}]";
        return null;
    }

    // [NAIMS-ISSUE:SNIPPET-ROOTS] 스니펫·영상 파일 루트 = CLASSIFICATIONDB 단일 지정
    //   예전에는 1~3순위(CLASSIFICATIONDB → 단주기 → 협대역)로 폴백 탐색했으나,
    //   "어느 폴더에서 온 파일인지"가 흐려지고 원음 폴더를 오탐할 위험이 있어 단일 루트로 고정했다.
    //   종류별 하위 폴더(SNIPPET / IMAGE / CTRYIMAGE) 분기는 그대로 유지된다.
    /// <summary>스니펫·영상 파일 참조 루트(CLASSIFICATIONDB 한 곳).</summary>
    public string ClassificationRoot { get; init; } =
        @"\\192.168.111.165\naims_share\MSU\CLASSIFICATIONDB";

    /// <summary>파일 제공자·점검이 쓰는 루트 목록(단일 원소). 기존 호출부 형태를 유지하는 어댑터.</summary>
    public IReadOnlyList<string> SnippetRoots => new[] { ClassificationRoot };

    // [찾기:세션] 한 세션 안에서 DryRun→Trial→Commit 을 같은 옵션으로 돌리기 위한 복제.
    /// <summary>실행 방식만 바꾼 복제본을 만든다(나머지 옵션은 그대로).</summary>
    public DbToDbOptions CloneWith(RunMode mode) => new()
    {
        SourceKind = SourceKind,
        SourceMode = SourceMode,
        SourceConnStr = SourceConnStr,
        TargetConnStr = TargetConnStr,
        Mode = mode,
        ExcludeCategories = ExcludeCategories,
        MaxRowsPerTable = MaxRowsPerTable,
        UseDecryption = UseDecryption,
        ClassFilter = ClassFilter,
        ForceReimportTables = ForceReimportTables,
        RebuildTargets = RebuildTargets,
        RebuildConfirmDatabase = RebuildConfirmDatabase,
        EmptyOnMissingFile = EmptyOnMissingFile,
        ManualFkMap = ManualFkMap,
        MissingFileActions = MissingFileActions,
        ConflictDecisions = ConflictDecisions,
        FrameDuplicateDecisions = FrameDuplicateDecisions,
        ClassificationRoot = ClassificationRoot,
    };
}
