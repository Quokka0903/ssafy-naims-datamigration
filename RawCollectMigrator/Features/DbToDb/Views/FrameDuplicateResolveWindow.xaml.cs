using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

public partial class FrameDuplicateResolveWindow : Window
{
    public FrameDuplicateResolveWindow(IReadOnlyList<FrameDuplicateCandidate> candidates, string? decisionPath = null)
    {
        InitializeComponent();
        ViewModel = new(candidates, FrameDuplicateStore.Load(decisionPath), d => FrameDuplicateStore.Save(d, decisionPath), new WpfDialogService(() => this));
        DialogViewModel.Attach(this, ViewModel);
    }
    public FrameDuplicateResolveViewModel ViewModel { get; }
    public IReadOnlyDictionary<string, FrameDuplicateDecision>? Result => ViewModel.Result;
}
