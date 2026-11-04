using System.Windows;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>멱등 충돌 해결 창. 화면 로직은 <see cref="ConflictResolveViewModel"/> 에 있다.</summary>
public partial class ConflictResolveWindow : Window
{
    public ConflictResolveWindow(MigrationReport report)
    {
        InitializeComponent();
        ViewModel = new ConflictResolveViewModel(report, new WpfDialogService(() => this));
        DialogViewModel.Attach(this, ViewModel);
    }

    public ConflictResolveViewModel ViewModel { get; }

    /// <summary>저장한 결정. 취소하면 null.</summary>
    public IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision>? Result => ViewModel.Result;
}
