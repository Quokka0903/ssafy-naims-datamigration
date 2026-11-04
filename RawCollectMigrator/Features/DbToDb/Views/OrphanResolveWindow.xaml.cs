using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

/// <summary>고아 레코드 해결 창. 화면 로직은 <see cref="OrphanResolveViewModel"/> 에 있다.</summary>
public partial class OrphanResolveWindow : Window
{
    public OrphanResolveWindow(MigrationReport report, DbToDbOptions opt)
    {
        InitializeComponent();
        ViewModel = new OrphanResolveViewModel(report, opt, new WpfDialogService(() => this));
        DialogViewModel.Attach(this, ViewModel);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    public OrphanResolveViewModel ViewModel { get; }

    /// <summary>저장한 결정(결정 키 → 부모 소스 PK, 0 = 버림). 취소하면 null.</summary>
    public Dictionary<string, long>? Result => ViewModel.Result;
}
