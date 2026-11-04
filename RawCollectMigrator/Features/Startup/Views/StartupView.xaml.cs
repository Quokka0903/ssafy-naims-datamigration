using System.Windows;
using System.Windows.Controls;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Views;
using RawCollectMigrator.Features.Startup.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.Startup.Views;

/// <summary>
/// 연결 · 경로 설정 화면. 데이터 · 명령은 <see cref="StartupViewModel"/> 이 갖고,
/// 여기서는 연결 탐색 창을 띄우는 일만 한다.
/// </summary>
public partial class StartupView : UserControl
{
    public StartupView()
    {
        InitializeComponent();
        ViewModel = new StartupViewModel(new WpfDialogService(() => Window.GetWindow(this)), Discover);
        DataContext = ViewModel;
        Loaded += async (_, _) => await ViewModel.OnLoadedAsync();
    }

    public StartupViewModel ViewModel { get; }

    /// <summary>[작업 시작] 을 눌렀을 때 발생. MainWindow 가 작업 화면으로 전환한다.</summary>
    public event EventHandler? StartRequested
    {
        add => ViewModel.StartRequested += value;
        remove => ViewModel.StartRequested -= value;
    }

    /// <summary>연결 탐색 창을 띄운다. 취소면 null.</summary>
    private DiscoveredEndpoints? Discover()
    {
        var win = new EndpointBrowserWindow { Owner = Window.GetWindow(this) };
        return win.ShowDialog() == true ? new DiscoveredEndpoints(win.PickedSource, win.PickedTarget) : null;
    }
}
