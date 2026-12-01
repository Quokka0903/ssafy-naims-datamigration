using System.Windows;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:DB선택]
/// <summary>타겟 DB 선택 창. 화면 로직은 <see cref="TargetDatabasePickerViewModel"/> 에 있다.</summary>
public partial class TargetDatabasePickerWindow : Window
{
    public TargetDatabasePickerWindow(string serverConnStr, string serverLabel)
    {
        InitializeComponent();
        ViewModel = new TargetDatabasePickerViewModel(serverConnStr, serverLabel);
        DialogViewModel.Attach(this, ViewModel);
        Loaded += async (_, _) => await ViewModel.LoadCommand.ExecuteAsync();
    }

    public TargetDatabasePickerViewModel ViewModel { get; }

    /// <summary>창을 띄워 DB 하나를 고르게 한다. 취소하면 null.</summary>
    public static string? Pick(Window owner, string serverConnStr, string serverLabel)
    {
        var win = new TargetDatabasePickerWindow(serverConnStr, serverLabel) { Owner = owner };
        return win.ShowDialog() == true ? win.ViewModel.PickedDatabase : null;
    }
}
