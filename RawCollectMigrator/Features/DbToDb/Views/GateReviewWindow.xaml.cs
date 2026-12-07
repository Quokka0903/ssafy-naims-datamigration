using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:게이트승인창]
/// <summary>리허설 결과 검토 · 실제 이관 승인 창. 화면 로직은 <see cref="GateReviewViewModel"/> 에 있다.</summary>
public partial class GateReviewWindow : Window, IResolveDialogs
{
    // [찾기:고아해결] 리허설 리포트를 함께 받으면 [고아 레코드 해결] 버튼이 열린다.
    public GateReviewWindow(GateScore gate, DbToDbOptions opt, string sessionDir,
                            MigrationReport? report, bool reviewOnly = false)
    {
        InitializeComponent();
        ViewModel = new GateReviewViewModel(gate, opt, sessionDir, report, reviewOnly,
                                            new WpfDialogService(() => this), this);
        DialogViewModel.Attach(this, ViewModel);
    }

    public GateReviewViewModel ViewModel { get; }

    /// <summary>승인자. 승인하지 않았으면 null.</summary>
    public string? Approver => ViewModel.Approver;

    Dictionary<string, long>? IResolveDialogs.ResolveOrphans(MigrationReport report, DbToDbOptions opt)
    {
        var w = new OrphanResolveWindow(report, opt) { Owner = this };
        return w.ShowDialog() == true ? w.Result : null;
    }

    IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision>? IResolveDialogs.ResolveMissingFiles(MigrationReport report)
    {
        var w = new MissingFileResolveWindow(report) { Owner = this };
        return w.ShowDialog() == true ? w.Result : null;
    }

    IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision>? IResolveDialogs.ResolveConflicts(MigrationReport report)
    {
        var w = new ConflictResolveWindow(report) { Owner = this };
        return w.ShowDialog() == true ? w.Result : null;
    }

    IReadOnlyDictionary<string, FrameDuplicateDecision>? IResolveDialogs.ResolveFrameDuplicates(MigrationReport report)
    {
        var window = new FrameDuplicateResolveWindow(report.Tables.SelectMany(t => t.FrameDuplicateCandidates).ToArray()) { Owner = this };
        return window.ShowDialog() == true ? window.Result : null;
    }
}
