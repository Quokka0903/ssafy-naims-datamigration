using System.Windows;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Shell;

/// <summary>
/// 주 창. 화면 전환 · 접속 바는 <see cref="MainWindowViewModel"/> 이 갖고,
/// 여기서는 시작 화면의 [작업 시작] 을 받아 세 탭을 자동으로 준비시키는 일만 한다.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Infrastructure.DarkTitleBar.Apply(this);
        ViewModel =new MainWindowViewModel(new WpfDialogService(() => this),
                                            () => CollectionTab.ViewModel.IsRunning);
        DataContext = ViewModel;

        // [찾기:시작화면] 접속·경로 설정을 먼저 받고, 확인된 뒤에야 작업 화면을 연다.
        Setup.StartRequested += (_, _) => EnterWorkspace();

        // [찾기:지난결과탭] 결과 대조는 DB→DB 화면의 지금 접속으로 한다 — 여는 일은 그쪽에 맡긴다.
        PastResultsTab.Attach(dir => DbToDbTab.ViewModel.OpenPastSession(dir));
    }

    public MainWindowViewModel ViewModel { get; }

    private void EnterWorkspace()
    {
        CollectionTab.ViewModel.SyncPathFromSession();
        ViewModel.EnterWorkspace();

        // [찾기:자동스캔] 진입 직후 각 탭을 준비 상태로 만든다.
        //   버튼을 하나씩 누르지 않아도 목록·카운트가 채워져 있어야 바로 일을 시작할 수 있다.
        //   전부 백그라운드이고 실패해도 화면을 막지 않는다(개별 [스캔]으로 다시 돌릴 수 있음).
        _ = AutoStartTabsAsync();
    }

    /// <summary>진입 직후 세 탭을 자동으로 준비시킨다(수집 폴더 스캔 · 발췌 스캔 · DB→DB 카운트).</summary>
    private async Task AutoStartTabsAsync()
    {
        try { await CollectionTab.ViewModel.AutoScanAsync(); }
        catch { /* 자동 준비 실패가 작업 화면을 막지 않는다 */ }

        try { await ExtractTab.AutoScanAsync(); } catch { /* 위와 같음 */ }
        try { await DbToDbTab.AutoStartAsync(); } catch { /* 위와 같음 */ }
    }
}
