using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.Startup.ViewModels;

// [찾기:시작화면] [찾기:접속설정]
/// <summary>
/// 앱을 켜면 가장 먼저 뜨는 연결·경로 설정 화면.
///
/// 이 화면의 존재 이유: 예전에는 작업 탭이 바로 열리고 탭마다 접속칸이 따로 있어,
/// "지금 어느 서버에 붙어 있는지"가 화면마다 달랐다. 이제 접속·경로는 <see cref="AppSession"/>
/// 한 곳에만 있고, 타겟 연결이 확인되기 전에는 작업 화면으로 넘어갈 수 없다.
///
/// 소스(구 NAIMS)는 DB→DB 이관에만 필요하므로 확인하지 않아도 진행할 수 있다.
///
/// 입력칸 속성의 공개 setter 는 "사용자가 고친 것" 이다(단일 원본 반영 · 안내 갱신이 따른다).
/// 코드가 값을 채울 때는 <c>Put…</c> 도우미로 필드만 바꾸고 알린다 — 옛 화면의 _loading 가드 역할.
/// </summary>
public sealed partial class StartupViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Func<DiscoveredEndpoints?> _discover;
    /// <summary>자동 점검이 이미 한 번 돌았는지(설정 화면으로 되돌아올 때 중복 실행 방지).</summary>
    private bool _autoChecked;

    private string _targetConn = "";
    private string _sourceConn = "";
    private string _msuRoot = "";
    private string _classRoot = "";
    private string _collectRoot = "";
    private string _nbRoot = "";
    private string _sdRoot = "";
    private bool _saveCredentials;
    private string _targetStatus = "연결을 확인해야 작업을 시작할 수 있습니다.";
    private string _sourceStatus = "파일 이관(수집·발췌)만 할 경우에는 비워 두어도 됩니다.";
    private string _pathStatus = "";
    private string _readyText = "";
    private IReadOnlyList<ConnectionProfile> _targetRecents = Array.Empty<ConnectionProfile>();
    private IReadOnlyList<ConnectionProfile> _sourceRecents = Array.Empty<ConnectionProfile>();
    private ConnectionProfile? _selectedTargetRecent;
    private ConnectionProfile? _selectedSourceRecent;

    /// <param name="dialogs">메시지 · 폴더 고르기 창구.</param>
    /// <param name="discover">연결 탐색 창을 띄워 고른 결과를 돌려주는 함수(취소면 null).</param>
    public StartupViewModel(IDialogService dialogs, Func<DiscoveredEndpoints?> discover)
    {
        _dialogs = dialogs;
        _discover = discover;

        VerifyTargetCommand = new AsyncRelayCommand(VerifyTargetAsync);
        VerifySourceCommand = new AsyncRelayCommand(VerifySourceAsync);
        DiscoverCommand = new RelayCommand(Discover);
        ForgetTargetCommand = new RelayCommand(ForgetTarget);
        ForgetSourceCommand = new RelayCommand(ForgetSource);
        ResetSourceCommand = new RelayCommand(ResetSource);
        ToDirectCommand = new RelayCommand(ToDirect);
        DsnLessCommand = new RelayCommand(DsnLess);
        PickFolderCommand = new RelayCommand(p => PickFolder(p as string));
        DeriveFromMsuCommand = new RelayCommand(DeriveFromMsu);
        SaveOnlyCommand = new RelayCommand(SaveOnly);
        StartCommand = new RelayCommand(Start, () => S.IsReady);
    }

    /// <summary>[작업 시작] 을 눌렀을 때 발생. MainWindow 가 작업 화면으로 전환한다.</summary>
    public event EventHandler? StartRequested;

    private static AppSession S => AppSession.Current;

    public ICommand VerifyTargetCommand { get; }
    public ICommand VerifySourceCommand { get; }
    public ICommand DiscoverCommand { get; }
    public ICommand ForgetTargetCommand { get; }
    public ICommand ForgetSourceCommand { get; }
    public ICommand ResetSourceCommand { get; }
    public ICommand ToDirectCommand { get; }
    public ICommand DsnLessCommand { get; }
    /// <summary>폴더 고르기. 매개변수는 칸 이름: Msu · Class · Collect · Nb · Sd.</summary>
    public ICommand PickFolderCommand { get; }
    public ICommand DeriveFromMsuCommand { get; }
    public ICommand SaveOnlyCommand { get; }
    public ICommand StartCommand { get; }

    // ── 상태 문구 ──────────────────────────────────────────────

    public string TargetStatus { get => _targetStatus; private set => SetProperty(ref _targetStatus, value); }
    public string SourceStatus { get => _sourceStatus; private set => SetProperty(ref _sourceStatus, value); }
    public string PathStatus { get => _pathStatus; private set => SetProperty(ref _pathStatus, value); }
    public string ReadyText { get => _readyText; private set => SetProperty(ref _readyText, value); }

    // ── 접속 입력 ──────────────────────────────────────────────

    /// <summary>타겟 접속 문자열 칸. 바뀌면 TargetVerified 가 자동으로 풀린다.</summary>
    public string TargetConn
    {
        get => _targetConn;
        set
        {
            if (!SetProperty(ref _targetConn, value)) return;
            S.TargetConn = value.Trim();
            TargetStatus = "접속 문자열이 바뀌었습니다 — [연결 확인]을 다시 눌러 주세요.";
            Refresh();
        }
    }

    /// <summary>소스 접속 문자열 칸.</summary>
    public string SourceConn
    {
        get => _sourceConn;
        set
        {
            if (!SetProperty(ref _sourceConn, value)) return;
            S.SourceConn = value.Trim();
            Refresh();
        }
    }

    /// <summary>소스 종류 Oracle 단추. 전환 시 손대지 않은 기본 템플릿이면 해당 종류 템플릿으로 바꾼다.</summary>
    public bool IsOracle
    {
        get => S.SourceKind == DbProviderKind.Oracle;
        set { if (value) ChangeSourceKind(DbProviderKind.Oracle); }
    }

    /// <summary>소스 종류 MsSQL 단추.</summary>
    public bool IsMsSql
    {
        get => S.SourceKind == DbProviderKind.MsSql;
        set { if (value) ChangeSourceKind(DbProviderKind.MsSql); }
    }

    /// <summary>접속 방식 목록의 위치: 0 = ODBC, 1 = 다이렉트. 형식이 완전히 달라 손대지 않은 템플릿이면 교체한다.</summary>
    public int ModeIndex
    {
        get => S.SourceMode == DbConnectionMode.Direct ? 1 : 0;
        set
        {
            var mode = value == 1 ? DbConnectionMode.Direct : DbConnectionMode.Odbc;
            if (mode == S.SourceMode) return;
            S.SourceMode = mode;
            OnPropertyChanged();
            SwapTemplateIfUntouched();
            Refresh();
        }
    }

    // ── 경로 입력 ──────────────────────────────────────────────

    /// <summary>MSU 루트 칸. 단일 원본에는 [하위 폴더 채우기] · 저장 때 반영한다.</summary>
    public string MsuRoot { get => _msuRoot; set => SetProperty(ref _msuRoot, value); }

    public string ClassRoot { get => _classRoot; set => SetPath(ref _classRoot, value, v => S.ClassificationRoot = v); }
    public string CollectRoot { get => _collectRoot; set => SetPath(ref _collectRoot, value, v => S.CollectRawRoot = v); }
    public string NbRoot { get => _nbRoot; set => SetPath(ref _nbRoot, value, v => S.NarrowBandRoot = v); }
    public string SdRoot { get => _sdRoot; set => SetPath(ref _sdRoot, value, v => S.ShortPeriodRoot = v); }

    // [찾기:비밀번호저장]
    /// <summary>[비밀번호까지 저장]. 끄면 <b>이미 저장된</b> 비밀번호까지 지운다 —
    /// 껐는데 옛 비밀번호가 파일에 남아 있으면 껐다는 말이 거짓이 된다.</summary>
    public bool SaveCredentials
    {
        get => _saveCredentials;
        set
        {
            if (!SetProperty(ref _saveCredentials, value)) return;
            S.SaveCredentials = value;
            if (!value) ConnectionVault.ClearSecrets();
            S.Save();
            RefreshRecents();
        }
    }

    // ── 화면 진입 ──────────────────────────────────────────────

    /// <summary>화면이 뜰 때: 단일 원본 값을 채우고, 처음 한 번은 연결을 스스로 확인한다.</summary>
    public async Task OnLoadedAsync()
    {
        LoadFromSession();
        await AutoCheckAsync();   // [찾기:자동점검] 켜자마자 스스로 확인한다
    }

    // [찾기:자동점검]
    /// <summary>
    /// 화면이 뜨자마자 타겟·소스 연결을 스스로 확인한다.
    /// 사용자가 버튼을 하나씩 누르지 않아도 "기본 설정 그대로면 바로 시작 가능한" 상태로 만든다.
    /// 배경에서 돌며 UI 를 막지 않고, 실패해도 화면은 그대로 쓸 수 있다(수동 재시도 가능).
    /// </summary>
    private async Task AutoCheckAsync()
    {
        if (_autoChecked) return;
        _autoChecked = true;

        TargetStatus = "자동 확인 중…";
        SourceStatus = "자동 확인 중…";

        await VerifyTargetAsync();
        await VerifySourceAsync();   // 소스는 실패해도 진행을 막지 않는다(파일 이관 전용 사용 대비)
    }

    /// <summary>AppSession 값을 화면 칸에 채운다(사용자 입력 처리는 일어나지 않는다).</summary>
    private void LoadFromSession()
    {
        PutTargetConn(S.TargetConn);
        PutSourceConn(S.SourceConn);
        RaiseSourceShape();
        Put(ref _msuRoot, S.MsuRoot, nameof(MsuRoot));
        Put(ref _classRoot, S.ClassificationRoot, nameof(ClassRoot));
        Put(ref _collectRoot, S.CollectRawRoot, nameof(CollectRoot));
        Put(ref _nbRoot, S.NarrowBandRoot, nameof(NbRoot));
        Put(ref _sdRoot, S.ShortPeriodRoot, nameof(SdRoot));
        Put(ref _saveCredentials, S.SaveCredentials, nameof(SaveCredentials));

        CheckPaths();
        RefreshRecents();
        Refresh();
    }

    // ── 값 채우기 도우미(사용자 입력 처리 없이) ─────────────────

    private void Put<T>(ref T field, T value, string name)
    {
        field = value;
        OnPropertyChanged(name);
    }

    private void PutTargetConn(string value) => Put(ref _targetConn, value, nameof(TargetConn));
    private void PutSourceConn(string value) => Put(ref _sourceConn, value, nameof(SourceConn));

    /// <summary>소스 종류 · 방식이 코드로 바뀌었음을 단추 · 목록에 알린다.</summary>
    private void RaiseSourceShape()
    {
        OnPropertyChanged(nameof(IsOracle));
        OnPropertyChanged(nameof(IsMsSql));
        OnPropertyChanged(nameof(ModeIndex));
    }

    /// <summary>경로 칸을 사용자가 고쳤을 때: 단일 원본에 반영하고 접근 가능 여부를 다시 본다.</summary>
    private void SetPath(ref string field, string value, Action<string> store,
                         [CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName)) return;
        store(value.Trim());
        CheckPaths();
    }

    // ── 시작 / 저장 ────────────────────────────────────────────

    /// <summary>타겟 확인 여부에 따라 [작업 시작] 활성 상태와 안내 문구를 갱신한다.</summary>
    private void Refresh()
    {
        CommandManager.InvalidateRequerySuggested();
        ReadyText = S.IsReady
            ? "타겟 확인됨 — 시작할 수 있습니다."
            : "① 타겟 [연결 확인]을 통과해야 시작할 수 있습니다.";

        HintEmptyPassword();
    }

    // [찾기:비밀번호입력] 비밀번호는 소스코드·설정파일에 평문으로 두지 않는다.
    //   현장·실운영 계정의 기본 접속문자열은 "Pwd=" 가 비어 있고, 여기서 한 번 채워 넣어야 한다.
    //   한 번 붙고 나면 ConnectionVault 가 DPAPI 로 기억하므로 다음부터는 자동으로 채워진다.
    /// <summary>비밀번호 칸이 비어 있으면 그 사실을 상태줄에 알린다(사용자 입력 없이는 접속이 안 되므로).</summary>
    private void HintEmptyPassword()
    {
        if (SecretStore.NeedsPassword(S.TargetConn) && !S.TargetVerified)
            TargetStatus = "🔑 비밀번호가 비어 있습니다 — 접속문자열의 Password= 뒤에 입력한 뒤 [연결 확인]을 누르세요. " +
                           "(한 번 붙고 나면 이 대상은 기억되어 다음부터 자동으로 채워집니다)";

        if (SecretStore.NeedsPassword(S.SourceConn) && !S.SourceVerified)
            SourceStatus = "🔑 비밀번호가 비어 있습니다 — 접속문자열의 Pwd= 뒤에 입력한 뒤 [연결 확인]을 누르세요. " +
                           "(파일 이관만 할 경우에는 비워 두어도 됩니다)";
    }

    private void SaveOnly()
    {
        Persist();
        _dialogs.ShowInfo("설정을 저장했습니다.\n\n" + AppSession.ConfigPath, "설정 저장");
    }

    private void Start()
    {
        Persist();
        StartRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Persist()
    {
        S.MsuRoot = MsuRoot.Trim();
        S.SaveCredentials = SaveCredentials;
        if (!S.SaveCredentials) ConnectionVault.ClearSecrets();
        S.Save();
    }

    // ── 경로 ──────────────────────────────────────────────────

    /// <summary>폴더 고르기. 지금 칸의 경로가 있으면 그곳에서, 없으면 MSU 루트에서 연다.</summary>
    private void PickFolder(string? which)
    {
        var (title, current) = which switch
        {
            "Msu" => ("MSU 루트 폴더 선택", MsuRoot),
            "Class" => ("CLASSIFICATIONDB 폴더 선택", ClassRoot),
            "Collect" => ("수집원음자료 폴더 선택", CollectRoot),
            "Nb" => ("협대역원음자료 폴더 선택", NbRoot),
            "Sd" => ("단주기원음자료 폴더 선택", SdRoot),
            _ => throw new ArgumentOutOfRangeException(nameof(which), which, "알 수 없는 경로 칸"),
        };
        var start = Directory.Exists(current.Trim()) ? current.Trim() : S.MsuRoot;
        if (_dialogs.PickFolder(title, start) is not { } picked) return;

        switch (which)
        {
            case "Msu": MsuRoot = picked; break;
            case "Class": ClassRoot = picked; break;
            case "Collect": CollectRoot = picked; break;
            case "Nb": NbRoot = picked; break;
            default: SdRoot = picked; break;
        }
    }

    /// <summary>MSU 루트에서 하위 4개 폴더를 유추해 채운다.</summary>
    private void DeriveFromMsu()
    {
        S.MsuRoot = MsuRoot.Trim();
        S.DeriveFromMsu();
        LoadFromSession();
    }

    /// <summary>각 폴더의 접근 가능 여부를 표시한다(존재하지 않아도 진행은 막지 않는다).</summary>
    private void CheckPaths()
    {
        static string Mark(string label, string path) =>
            $"{label} {(Directory.Exists(path) ? "✓" : "✗")}";

        PathStatus = string.Join("   ·   ", new[]
        {
            Mark("CLASSIFICATION", ClassRoot.Trim()),
            Mark("수집원음", CollectRoot.Trim()),
            Mark("협대역", NbRoot.Trim()),
            Mark("단주기", SdRoot.Trim()),
        }) + "     (✗ 는 지금 접근이 안 되는 폴더입니다 — 해당 작업만 못 할 뿐 시작은 가능합니다)";
    }
}
