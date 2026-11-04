using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

/// <summary>파일 부재 해결 창. 화면 로직은 <see cref="MissingFileResolveViewModel"/> 에 있다.</summary>
public partial class MissingFileResolveWindow : Window
{
    public MissingFileResolveWindow(MigrationReport report)
    {
        InitializeComponent();
        ViewModel = new MissingFileResolveViewModel(report, new WpfDialogService(() => this));
        DialogViewModel.Attach(this, ViewModel);
    }

    public MissingFileResolveViewModel ViewModel { get; }

    /// <summary>사용자가 저장한 결정(파일명 → 결정). 취소하면 null.</summary>
    public IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision>? Result => ViewModel.Result;
}
