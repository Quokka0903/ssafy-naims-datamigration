using System.Windows.Input;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Shell;

/// <summary>
/// 주 창: 시작 화면(연결 · 경로 설정)과 작업 화면(세 탭) 사이 전환, 상단 접속 바.
/// 각 탭의 내용은 탭 자신의 ViewModel 이 갖는다.
/// </summary>
public sealed class MainWindowViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Func<bool> _isBusy;
    private bool _isWorkspaceVisible;
    private string _connectionSummary = "";

    /// <param name="dialogs">메시지 창구.</param>
    /// <param name="isBusy">탭에서 이관이 돌고 있는지(그동안은 연결 설정으로 돌아가지 않는다).</param>
    public MainWindowViewModel(IDialogService dialogs, Func<bool> isBusy)
    {
        _dialogs = dialogs;
        _isBusy = isBusy;
        OpenSetupCommand = new RelayCommand(OpenSetup);
    }

    /// <summary>[⚙ 연결 설정] — 작업을 멈추고 시작 화면으로 되돌아간다.</summary>
    public ICommand OpenSetupCommand { get; }

    /// <summary>작업 화면(세 탭)이 보이는지. 아니면 시작 화면이 보인다.</summary>
    public bool IsWorkspaceVisible
    {
        get => _isWorkspaceVisible;
        private set
        {
            if (SetProperty(ref _isWorkspaceVisible, value)) OnPropertyChanged(nameof(IsSetupVisible));
        }
    }

    public bool IsSetupVisible => !IsWorkspaceVisible;

    // [찾기:접속바] 지금 어디에 붙어 있는지를 항상 보이게 둔다.
    /// <summary>상단 접속 바 문구(작업 화면에 들어올 때의 세션 값).</summary>
    public string ConnectionSummary { get => _connectionSummary; private set => SetProperty(ref _connectionSummary, value); }

    /// <summary>시작 화면을 닫고 작업 화면으로 전환한다. 접속 바를 현재 세션 값으로 채운다.</summary>
    public void EnterWorkspace()
    {
        ConnectionSummary = AppSession.Current.Summary;
        IsWorkspaceVisible = true;
    }

    private void OpenSetup()
    {
        if (_isBusy())
        {
            _dialogs.ShowWarning("실행 중에는 연결 설정을 바꿀 수 없습니다. 먼저 중지하세요.", "연결 설정");
            return;
        }
        IsWorkspaceVisible = false;
    }
}
