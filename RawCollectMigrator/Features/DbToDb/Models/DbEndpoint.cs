using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>탐색으로 찾은 DB 접속 후보 한 건.</summary>
public sealed class DbEndpoint : INotifyPropertyChanged
{
    /// <summary>DB 종류(MsSql/Oracle).</summary>
    public DbProviderKind Kind { get; init; }

    /// <summary>호스트명 또는 IP. DSN 만 있고 호스트를 모르면 빈 문자열.</summary>
    public string Host { get; init; } = "";

    /// <summary>TCP 포트. 모르면 0.</summary>
    public int Port { get; init; }

    /// <summary>MsSQL 명명 인스턴스명 또는 Oracle SERVICE_NAME/SID.</summary>
    public string Instance { get; init; } = "";

    /// <summary>DSN 별칭(ODBC 경유 후보일 때만).</summary>
    public string Dsn { get; init; } = "";

    /// <summary>어디서 알아냈는지("ODBC-DSN" / "tnsnames" / "UDP1434" / "PortScan" / "수동").</summary>
    public string Origin { get; init; } = "";

    private string _version = "";
    /// <summary>지문 채취로 알아낸 버전(모르면 빈 문자열).</summary>
    public string Version { get => _version; set => Set(ref _version, value); }

    private ProbeState _state = ProbeState.Unknown;
    public ProbeState State
    {
        get => _state;
        set { if (Set(ref _state, value)) { OnChanged(nameof(StateText)); OnChanged(nameof(IsUsable)); } }
    }

    private string _detail = "";
    /// <summary>판정 근거·에러 메시지.</summary>
    public string Detail { get => _detail; set => Set(ref _detail, value); }

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>이관에 곧바로 쓸 수 있는 상태인지(접속 성공).</summary>
    public bool IsUsable => State == ProbeState.Connected;

    public string KindText => Kind == DbProviderKind.Oracle ? "Oracle" : "MsSQL";

    public string Target => Dsn.Length > 0
        ? $"DSN={Dsn}" + (Host.Length > 0 ? $" ({Host}:{Port})" : "")
        : (Host.Length > 0 ? $"{Host}:{Port}" : "(불명)")
          + (Instance.Length > 0 ? "/" + Instance : "");

    public string StateText => State switch
    {
        ProbeState.Unknown       => "미확인",
        ProbeState.Unreachable   => "✗ 미도달",
        ProbeState.ServiceStopped => "⏻ 서비스 정지",
        ProbeState.PortOpen      => "· 포트 열림",
        ProbeState.Reachable     => "○ 서버 응답",
        ProbeState.AuthRequired  => "◐ 계정 필요",
        ProbeState.WrongDatabase => "◐ DB명 불일치",
        ProbeState.Locked        => "⚠ 계정 잠김",
        ProbeState.Connected     => "✅ 접속 성공",
        _ => "",
    };

    /// <summary>
    /// 이 엔드포인트로 접속하기 위한 접속문자열을 만든다.
    /// 비밀번호를 넘기지 않으면 자리만 비워 둔 템플릿을 돌려준다(화면 표시용).
    /// </summary>
    /// <param name="mode">ODBC/다이렉트. DSN 후보는 ODBC 만 의미가 있다.</param>
    /// <param name="user">계정(비우면 템플릿).</param>
    /// <param name="password">비밀번호(비우면 템플릿).</param>
    /// <param name="integrated">MsSQL 통합 인증 사용 여부.</param>
    /// <param name="database">
    /// MsSQL 데이터베이스. 비우면 <c>Database=</c> 를 아예 넣지 않는다(계정 기본 DB 로 붙는다 — 접속 시험·DB 목록 조회용).
    /// [찾기:DB선택] 예전에는 여기에 <c>master</c> 를 박아, 서버만 고르면 타겟이 master 가 됐다(2026-12-01 매핑 붕괴).
    /// 타겟으로 쓸 때는 <see cref="Services.TargetDatabaseCatalog"/> 로 고른 DB 이름을 넘긴다.
    /// </param>
    public string BuildConnectionString(
        DbConnectionMode mode, string user = "", string password = "", bool integrated = false, string database = "")
    {
        if (Kind == DbProviderKind.Oracle)
        {
            if (mode == DbConnectionMode.Odbc)
            {
                var dsn = Dsn.Length > 0 ? Dsn : Instance;
                return $"DSN={dsn};Uid={user};Pwd={password};";
            }
            var svc = Instance.Length > 0 ? Instance : "XE";
            return $"User Id={user};Password={password};Data Source={Host}:{(Port > 0 ? Port : 1521)}/{svc};";
        }

        // MsSQL
        string server = Instance.Length > 0 && Port == 0
            ? $"{Host}\\{Instance}"
            : $"{Host},{(Port > 0 ? Port : 1433)}";

        string db = database.Length > 0 ? $"Database={database};" : "";
        if (mode == DbConnectionMode.Odbc)
        {
            if (Dsn.Length > 0) return $"DSN={Dsn};Uid={user};Pwd={password};" + db;
            var auth = integrated ? "Trusted_Connection=Yes;" : $"Uid={user};Pwd={password};";
            return $"Driver={{ODBC Driver 17 for SQL Server}};Server={server};{db}{auth}TrustServerCertificate=Yes;";
        }
        var a = integrated ? "Trusted_Connection=True;" : $"User Id={user};Password={password};";
        return $"Server=tcp:{server};{db}{a}Encrypt=True;TrustServerCertificate=True;Connect Timeout=5;";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    private bool Set<T>(ref T f, T v, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(f, v)) return false;
        f = v; OnChanged(n); return true;
    }
}
