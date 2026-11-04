using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

/// <summary>
/// DB→DB 이관 화면. 데이터 · 명령은 <see cref="DbToDbViewModel"/> 이 갖고,
/// 여기에는 하위 창 띄우기와 로그창 붙이기(대량 로그를 200ms 마다 한 번에)만 남긴다.
/// </summary>
public partial class DbToDbView : UserControl, IDbToDbWindows
{
    /// <summary>화면 로그 텍스트 상한(약 2MB). 넘으면 앞부분을 잘라낸다(파일 로그는 전체 보존).</summary>
    private const int LogMaxChars = 2 * 1024 * 1024;

    public DbToDbView()
    {
        InitializeComponent();
        ViewModel = new DbToDbViewModel(new WpfDialogService(() => Window.GetWindow(this)), this);
        DataContext = ViewModel;
        Loaded += (_, _) => ViewModel.OnLoaded();

        ViewModel.RunLog.Cleared += (_, _) => RunLog.Clear();
        ViewModel.Restore.RestoreLog.Cleared += (_, _) => RestoreLog.Clear();

        // [찾기:로그배치] 실행 로그는 큐에 모였다가 200ms 주기로 한 번에 화면에 붙는다.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) =>
        {
            Append(RunLog, ViewModel.RunLog.Drain());
            Append(RestoreLog, ViewModel.Restore.RestoreLog.Drain());
        };
        timer.Start();
    }

    public DbToDbViewModel ViewModel { get; }

    /// <summary>작업 화면 진입 직후 자동 준비(MainWindow 가 부른다).</summary>
    public Task AutoStartAsync() => ViewModel.AutoStartAsync();

    /// <summary>로그 조각을 붙이고 끝으로 스크롤한다. 너무 길어지면 앞부분을 절반 잘라 렌더 부하를 막는다.</summary>
    private static void Append(TextBox box, string? chunk)
    {
        if (chunk == null) return;
        box.AppendText(chunk);
        if (box.Text.Length > LogMaxChars)
            box.Text = "… (앞부분 생략 — 전체는 로그 파일 참조)\r\n" + box.Text[^(LogMaxChars / 2)..];
        box.ScrollToEnd();
    }

    // ── IDbToDbWindows ──

    private Window? OwnerWindow => Window.GetWindow(this);

    public void ShowResult(MigrationReport report, DbToDbOptions options) =>
        new MigrationResultWindow(report, options) { Owner = OwnerWindow }.Show();

    public void ReviewGate(GateScore gate, DbToDbOptions options, string sessionDir, MigrationReport? trial) =>
        new GateReviewWindow(gate, options, sessionDir, trial, reviewOnly: true) { Owner = OwnerWindow }.ShowDialog();

    public string? ApproveGate(GateScore gate, DbToDbOptions options, string sessionDir, MigrationReport? trial)
    {
        var win = new GateReviewWindow(gate, options, sessionDir, trial) { Owner = OwnerWindow };
        return win.ShowDialog() == true ? win.Approver : null;
    }

    public void ShowGramPreview(string? path) =>
        new GramPreviewWindow(path) { Owner = OwnerWindow }.ShowDialog();
}
