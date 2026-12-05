using System.Diagnostics.CodeAnalysis;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:연결탐색창]
/// <summary>
/// DB 접속 후보를 찾고(로컬 ODBC · TNS / 망 자동 발견 / 서브넷 스캔) 골라 접속 시험한 뒤
/// 소스 또는 타겟 접속문자열로 돌려준다.
/// 비밀번호는 바인딩하지 않는다 — 창이 PasswordBox 에서 읽어 <see cref="_password"/> 로 건넨다.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "취소 토큰은 스캔 한 번마다 만들고 그 스캔의 finally 에서 정리한다(스캔 사이에는 null).")]
public sealed class EndpointBrowserViewModel : DialogViewModel
{
    private readonly IDialogService _dialogs;
    private readonly Func<string> _password;
    private readonly Func<string, string, string?>? _pickDatabase;
    private CancellationTokenSource? _cts;
    private string _status = "대기";
    private double _progress;
    private string _cidr = "";
    private string _ports = "1433,1521,1522";
    private string _user = "";
    private bool _integrated;
    private int _modeIndex;
    private DbEndpoint? _selected;

    /// <param name="dialogs">메시지 창구.</param>
    /// <param name="password">창의 비밀번호 칸을 읽는 함수.</param>
    /// <param name="pickDatabase">
    /// [찾기:DB선택] 서버 접속문자열·표기를 받아 그 안의 DB 하나를 고르게 하는 함수(취소면 null).
    /// 타겟은 서버가 아니라 DB 까지 정해야 한다 — 비우면 [타겟으로 사용]이 막힌다.
    /// </param>
    public EndpointBrowserViewModel(IDialogService dialogs, Func<string> password,
                                    Func<string, string, string?>? pickDatabase = null)
    {
        _dialogs = dialogs;
        _password = password;
        _pickDatabase = pickDatabase;
        Header = $"연결 탐색 — 이 앱은 {OdbcCatalog.Bitness} 프로세스입니다 " +
                 "(같은 비트수의 ODBC 드라이버만 실제 접속에 쓸 수 있습니다)";
        Subnets = EndpointDiscovery.LocalSubnets().ToList();
        if (Subnets.Count > 0) _cidr = Subnets[0];

        // [찾기:계정자동채움] 이미 설정된 소스 접속문자열의 계정/비밀번호를 미리 채워 둔다.
        //   접속 판정을 누를 때마다 같은 값을 다시 타이핑하지 않게 하기 위함이다.
        //   (자격증명을 조합해 여러 번 시도하지는 않는다 — 잠금 방지)
        var sess = AppSession.Current;
        _user = AppSession.UserOf(sess.SourceConn);
        InitialPassword = AppSession.PasswordOf(sess.SourceConn);

        ScanLocalCommand = new AsyncRelayCommand(ScanLocalAsync);
        DiscoverBrowserCommand = new AsyncRelayCommand(DiscoverBrowserAsync);
        ScanSubnetCommand = new AsyncRelayCommand(ScanSubnetAsync, () => _cts == null);
        StopCommand = new RelayCommand(Stop, () => _cts != null);
        ProbeCommand = new AsyncRelayCommand(ProbeAsync);
        ClearLockCommand = new RelayCommand(ClearLock);
        UseAsSourceCommand = new RelayCommand(UseAsSource);
        UseAsTargetCommand = new RelayCommand(UseAsTarget);
        CloseCommand = new RelayCommand(() => Close(false));
    }

    public string Header { get; }
    public IReadOnlyList<string> Subnets { get; }
    public ObservableCollection<DbEndpoint> Rows { get; } = new();
    /// <summary>창이 비밀번호 칸에 처음 채울 값(현재 소스 접속문자열의 비밀번호).</summary>
    public string InitialPassword { get; }

    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public double ProgressPercent { get => _progress; private set => SetProperty(ref _progress, value); }
    public string Cidr { get => _cidr; set => SetProperty(ref _cidr, value ?? ""); }
    public string Ports { get => _ports; set => SetProperty(ref _ports, value ?? ""); }
    public string User { get => _user; set => SetProperty(ref _user, value ?? ""); }
    public bool Integrated { get => _integrated; set => SetProperty(ref _integrated, value); }
    /// <summary>0 = 자동 · 1 = ODBC · 2 = 다이렉트.</summary>
    public int ModeIndex { get => _modeIndex; set => SetProperty(ref _modeIndex, value); }

    public DbEndpoint? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) FillAccountFromSelection(); }
    }

    public (DbProviderKind Kind, DbConnectionMode Mode, string ConnStr)? PickedSource { get; private set; }
    public string? PickedTarget { get; private set; }

    public AsyncRelayCommand ScanLocalCommand { get; }
    public ICommand DiscoverBrowserCommand { get; }
    public ICommand ScanSubnetCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ProbeCommand { get; }
    public ICommand ClearLockCommand { get; }
    public ICommand UseAsSourceCommand { get; }
    public ICommand UseAsTargetCommand { get; }
    public ICommand CloseCommand { get; }

    /// <summary>목록에서 고른 항목이 DSN 이면, 그 DSN 에 등록된 계정으로 바꿔 준다.</summary>
    private void FillAccountFromSelection()
    {
        if (Selected is not { } ep || ep.Dsn.Length == 0) return;
        var dsn = OdbcCatalog.DataSources()
            .FirstOrDefault(d => d.Name.Equals(ep.Dsn, StringComparison.OrdinalIgnoreCase));
        if (dsn is { UserId.Length: > 0 }) User = dsn.UserId;
    }

    // ── ① 로컬 카탈로그 ─────────────────────────────────────────────
    private async Task ScanLocalAsync()
    {
        Status = "로컬 카탈로그 읽는 중…";
        try
        {
            var found = await Task.Run(() => EndpointDiscovery.FromLocalCatalog());
            MergeInto(found);

            int drivers = OdbcCatalog.DriversDetailed().Count(d => d.UsableHere);
            int tnsFiles = TnsCatalog.LocateFiles().Count;
            Status = $"로컬 — 후보 {found.Count}건 · 사용 가능 드라이버 {drivers}개 · tnsnames {tnsFiles}개";
        }
        catch (Exception ex)
        {
            Status = "로컬 탐색 오류: " + ex.Message;
        }
    }

    // ── ② 망 자동 발견 ──────────────────────────────────────────────
    private async Task DiscoverBrowserAsync()
    {
        Status = "UDP 1434 브로드캐스트 응답 수집 중…";
        try
        {
            var found = await EndpointDiscovery.DiscoverSqlBrowserAsync();
            MergeInto(found);
            Status = found.Count > 0
                ? $"망 발견 — SQL Server 인스턴스 {found.Count}건"
                : "망 발견 — 응답 없음 (SQL Browser 미가동이거나 UDP 1434 차단. '없음'이 아니라 '확인 불가'입니다)";
        }
        catch (Exception ex)
        {
            Status = "망 발견 오류: " + ex.Message;
        }
    }

    // ── ③ 서브넷 스캔 ───────────────────────────────────────────────
    private async Task ScanSubnetAsync()
    {
        if (_cts != null) return;
        var cidr = Cidr.Trim();
        if (!TryParsePorts(out var ports) || !TryExpand(cidr, out var hosts)) return;

        // 망 스캔은 반드시 사전 확인을 받는다.
        var confirm =
            $"다음 대역을 스캔합니다.\n\n" +
            $"  대역   : {cidr}   (호스트 {hosts.Count}개)\n" +
            $"  포트   : {string.Join(", ", ports)}\n" +
            $"  시도수 : {hosts.Count * ports.Length}회 TCP 연결\n\n" +
            "이 동작은 망 스캔이며 방화벽·IDS 로그에 기록됩니다.\n" +
            "사전 승인을 받은 대역인지 확인하고 진행하세요.";
        if (!_dialogs.ConfirmOkCancel(confirm, "서브넷 스캔 확인")) return;

        _cts = new CancellationTokenSource();
        ProgressPercent = 0;
        var progress = new Progress<EndpointDiscovery.ScanProgress>(p =>
        {
            ProgressPercent = p.Total > 0 ? 100.0 * p.Done / p.Total : 0;
            Status = $"스캔 [{p.Done}/{p.Total}] {p.Current}";
        });

        try
        {
            var found = await EndpointDiscovery.ScanSubnetAsync(cidr, ports, progress: progress, ct: _cts.Token);
            MergeInto(found);
            Status = $"스캔 완료 — 응답 {found.Count}건 " +
                     $"(프로토콜 확인 {found.Count(f => f.State >= ProbeState.Reachable)}건)";
            ProgressPercent = 100;
        }
        catch (OperationCanceledException) { Status = "스캔 중지됨"; }
        catch (Exception ex) { Status = "스캔 오류: " + ex.Message; }
        finally
        {
            _cts?.Dispose(); _cts = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private bool TryParsePorts(out int[] ports)
    {
        try
        {
            ports = Ports.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.Parse(s.Trim())).ToArray();
            if (ports.Length == 0) throw new FormatException("포트가 비었습니다.");
            return true;
        }
        catch (Exception ex)
        {
            _dialogs.ShowWarning("포트 목록을 해석할 수 없습니다: " + ex.Message, "서브넷 스캔");
            ports = Array.Empty<int>();
            return false;
        }
    }

    private bool TryExpand(string cidr, out List<string> hosts)
    {
        try { hosts = EndpointDiscovery.ExpandCidr(cidr); return true; }
        catch (Exception ex)
        {
            _dialogs.ShowWarning(ex.Message, "서브넷 스캔");
            hosts = new List<string>();
            return false;
        }
    }

    private void Stop()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    // ── ④ 접속 판정 ────────────────────────────────────────────────
    private async Task ProbeAsync()
    {
        var targets = Rows.Where(r => r.IsSelected).ToList();
        if (targets.Count == 0)
        {
            _dialogs.ShowWarning("[선택] 열을 체크한 항목이 없습니다.", "접속 시험");
            return;
        }

        string user = User.Trim();
        string pwd = _password();
        if (!Integrated && user.Length == 0)
        {
            _dialogs.ShowWarning("계정을 입력하거나 통합 인증을 선택하세요.\n\n" +
                          "자격증명을 자동으로 조합해 여러 번 시도하지 않습니다 — 계정 잠금을 막기 위함입니다.",
                          "접속 시험");
            return;
        }

        if (!PasswordAcceptable(pwd, "접속 시험")) return;

        int done = 0;
        try
        {
            foreach (var ep in targets)
            {
                var mode = ResolveMode(ep);
                Status = $"접속 시험 [{++done}/{targets.Count}] {ep.Target}";
                await EndpointDiscovery.ProbeCredentialsAsync(ep, mode, user, pwd, Integrated);
                ProgressPercent = 100.0 * done / targets.Count;
            }
            ReportProbe(targets);
        }
        catch (Exception ex) { Status = "접속 시험 오류: " + ex.Message; }
    }

    /// <summary>비밀번호를 접속문자열에 실을 수 있는지(';' 불가) 확인하고, 안 되면 안내하고 false.</summary>
    private bool PasswordAcceptable(string pwd, string title)
    {
        if (Integrated || SecretStore.PasswordProblem(pwd) is not { } why) return true;
        _dialogs.ShowWarning(why, title);
        return false;
    }

    private void ReportProbe(List<DbEndpoint> targets)
    {
        int ok = targets.Count(t => t.State == ProbeState.Connected);
        int auth = targets.Count(t => t.State == ProbeState.AuthRequired);
        int locked = targets.Count(t => t.State == ProbeState.Locked);
        Status = $"접속 시험 완료 — 성공 {ok} / 계정필요 {auth} / 잠김 {locked}";

        if (locked > 0)
            _dialogs.ShowWarning("⚠ 계정 잠김이 관측되었습니다.\n\n해당 호스트에 대한 추가 시도를 자동으로 차단했습니다.\n" +
                          "관리자가 계정 잠금을 해제한 뒤 [잠금 가드 해제]를 눌러 주세요.", "계정 잠김");
    }

    private void ClearLock()
    {
        if (!_dialogs.ConfirmOkCancel(
                "계정 잠금 가드를 해제합니다.\n\n실제로 계정 잠금이 풀린 뒤에만 눌러야 합니다.\n" +
                "잠긴 상태에서 재시도하면 잠금이 연장될 수 있습니다.", "잠금 가드 해제"))
            return;
        EndpointDiscovery.ClearLockGuard();
        Status = "잠금 가드 해제됨";
    }

    private DbConnectionMode ResolveMode(DbEndpoint ep) => ModeIndex switch
    {
        1 => DbConnectionMode.Odbc,
        2 => DbConnectionMode.Direct,
        // 자동: DSN 후보면 ODBC, 그 외에는 다이렉트
        _ => ep.Dsn.Length > 0 ? DbConnectionMode.Odbc : DbConnectionMode.Direct,
    };

    // ── 결과 반영 ──────────────────────────────────────────────────
    private void MergeInto(IEnumerable<DbEndpoint> found)
    {
        var merged = EndpointDiscovery.Merge(Rows.ToList(), found);
        Rows.Clear();
        foreach (var m in merged) Rows.Add(m);
    }

    // ── 선택 반환 ──────────────────────────────────────────────────
    private DbEndpoint? Current => Selected ?? Rows.FirstOrDefault(r => r.IsSelected);

    private void UseAsSource()
    {
        if (Current is not { } ep)
        {
            _dialogs.ShowWarning("목록에서 항목을 고르세요.", "소스로 사용");
            return;
        }

        if (!PasswordAcceptable(_password(), "소스로 사용")) return;

        var mode = ResolveMode(ep);
        // 비밀번호는 창에 입력한 값을 그대로 실어 보낸다(사용자가 방금 입력한 것).
        var conn = ep.BuildConnectionString(mode, User.Trim(), _password(), Integrated);
        PickedSource = (ep.Kind, mode, conn);
        Close(true);
    }

    private void UseAsTarget()
    {
        if (Current is not { } ep)
        {
            _dialogs.ShowWarning("목록에서 항목을 고르세요.", "타겟으로 사용");
            return;
        }
        if (ep.Kind != DbProviderKind.MsSql)
        {
            _dialogs.ShowWarning("타겟(NAIMS2)은 MsSQL 만 가능합니다.", "타겟으로 사용");
            return;
        }

        // [찾기:DB선택] 서버만으로는 타겟이 정해지지 않는다. 예전에는 여기서 Database=master 로 닫혀
        //   매핑이 22개 표 전부 무너졌다(2026-12-01). 서버 안의 DB 를 판정과 함께 보여 주고 고르게 한다.
        if (_pickDatabase == null)
        {
            _dialogs.ShowWarning("DB 선택 창이 연결되지 않았습니다 — 타겟 DB 를 고를 수 없습니다.", "타겟으로 사용");
            return;
        }
        if (!PasswordAcceptable(_password(), "타겟으로 사용")) return;
        var serverConn = ep.BuildConnectionString(DbConnectionMode.Direct, User.Trim(), _password(), Integrated);
        var db = _pickDatabase(serverConn, ep.Target);
        if (string.IsNullOrEmpty(db)) return;   // 취소 — 탐색 창은 그대로 둔다

        PickedTarget = ep.BuildConnectionString(DbConnectionMode.Direct, User.Trim(), _password(), Integrated, db);
        Close(true);
    }
}
