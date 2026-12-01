using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:연결탐색창]
/// <summary>연결 탐색 창. 화면 로직은 <see cref="EndpointBrowserViewModel"/> 에 있다.</summary>
public partial class EndpointBrowserWindow : Window
{
    public EndpointBrowserWindow()
    {
        InitializeComponent();
        // 비밀번호는 바인딩하지 않는다(PasswordBox 는 보안상 바인딩을 막아 두었다) — 필요할 때 읽어 건넨다.
        ViewModel = new EndpointBrowserViewModel(new WpfDialogService(() => this), () => PwdBox.Password,
            (serverConn, label) => TargetDatabasePickerWindow.Pick(this, serverConn, label));
        PwdBox.Password = ViewModel.InitialPassword;
        DialogViewModel.Attach(this, ViewModel);
        Loaded += async (_, _) => await ViewModel.ScanLocalCommand.ExecuteAsync();
    }

    public EndpointBrowserViewModel ViewModel { get; }

    public (DbProviderKind Kind, DbConnectionMode Mode, string ConnStr)? PickedSource => ViewModel.PickedSource;

    public string? PickedTarget => ViewModel.PickedTarget;
}
