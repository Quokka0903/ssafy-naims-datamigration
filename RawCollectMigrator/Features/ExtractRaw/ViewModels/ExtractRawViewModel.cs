using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows.Input;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Features.ExtractRaw.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.ExtractRaw.ViewModels;

/// <summary>
/// 발췌 원음 자료 → DB 이관 화면. 협대역 · 단주기 두 탭의 스캔 결과에서 고른 항목을
/// 사전 점검 · 시험 실행(INSERT 후 롤백) · 실제 이관한다.
/// 적재 대상 · 원음 경로의 단일 원본은 <see cref="AppSession"/>(시작 화면)이다.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "취소 토큰은 실행 한 번마다 만들고 그 실행의 finally 에서 정리한다(실행 사이에는 null).")]
public sealed class ExtractRawViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    /// <summary>진행 중인 이관/시험 실행을 취소하기 위한 토큰 소스. 실행 중이 아니면 null.</summary>
    private CancellationTokenSource? _migCts;
    private bool _autoScanned;
    private bool _skipDuplicates = true;
    private string _migTargetInfo = "현재 탭에서 선택된 항목";
    private string _progressText = "대기";
    private double _progressValue;
    private string _progressPercent = "0 %";

    /// <param name="dialogs">메시지 창구.</param>
    public ExtractRawViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        Nb = new ExtractTabViewModel(
            dialogs, "협대역원음자료 루트", "스캔 중...", "협대역 스캔 오류",
            ExtractScanner.ScanNarrowBand, NbSummaryOf,
            p => Session.NarrowBandRoot = p, UpdateMigTargetInfo);
        Sd = new ExtractTabViewModel(
            dialogs, "단주기원음자료 루트", "*.sd 스캔 중...", "단주기 스캔 오류",
            ExtractScanner.ScanShortPeriod, SdSummaryOf,
            p => Session.ShortPeriodRoot = p, UpdateMigTargetInfo);

        // [찾기:접속설정] 접속·경로의 단일 원본은 AppSession(시작 화면)이다.
        Session.PropertyChanged += (_, _) => OnPropertyChanged(nameof(TargetInfo));

        PreflightCommand = new AsyncRelayCommand(PreflightAsync, () => _migCts == null);
        DryRunCommand = new AsyncRelayCommand(DryRunAsync, () => _migCts == null);
        RunCommand = new AsyncRelayCommand(RunAsync, () => _migCts == null);
        CancelCommand = new RelayCommand(Cancel, () => _migCts != null);
    }

    /// <summary>접속·경로의 단일 원본.</summary>
    private static AppSession Session => AppSession.Current;

    public ExtractTabViewModel Nb { get; }
    public ExtractTabViewModel Sd { get; }

    public ICommand PreflightCommand { get; }
    public ICommand DryRunCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>적재 대상 안내(비밀번호는 지운다).</summary>
    public string TargetInfo =>
        "적재 대상 — " + AppSession.StripPassword(Session.TargetConn) + "     (변경은 상단 [⚙ 연결 설정])";

    /// <summary>PREC_SRC_SIG_NAME 이 이미 있으면 이관하지 않는다.</summary>
    public bool SkipDuplicates { get => _skipDuplicates; set => SetProperty(ref _skipDuplicates, value); }

    /// <summary>선택 · 이관 가능 건수와 선택 원음 용량.</summary>
    public string MigTargetInfo { get => _migTargetInfo; private set => SetProperty(ref _migTargetInfo, value); }

    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }
    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }
    public string ProgressPercent { get => _progressPercent; private set => SetProperty(ref _progressPercent, value); }

    /// <summary>화면이 열릴 때 경로를 단일 원본에서 다시 읽는다.</summary>
    public void SyncPathsFromSession()
    {
        Nb.Path = Session.NarrowBandRoot;
        Sd.Path = Session.ShortPeriodRoot;
        OnPropertyChanged(nameof(TargetInfo));
    }

    // [찾기:자동스캔]
    /// <summary>
    /// 작업 화면 진입 직후 협대역·단주기 폴더를 자동으로 스캔한다.
    /// 사용자가 탭마다 [스캔]을 눌러야 목록이 생기던 것을, 준비된 상태로 열리게 한다.
    /// 경로가 접근 불가면 조용히 건너뛴다(해당 작업만 못 할 뿐 화면은 정상).
    /// </summary>
    public async Task AutoScanAsync()
    {
        if (_autoScanned) return;
        _autoScanned = true;

        SyncPathsFromSession();
        if (Directory.Exists(Nb.Path.Trim())) await Nb.ScanAsync();
        if (Directory.Exists(Sd.Path.Trim())) await Sd.ScanAsync();
    }

    private static string NbSummaryOf(ExtractTabViewModel tab)
    {
        var items = tab.Items;
        int nonEmpty = items.Count(i => i.WavCount > 0);
        int shown = items.Count(tab.IsVisible);
        long size = items.Where(i => i.WavCount > 0).Sum(i => i.WavTotalBytes);
        int algOk = items.Count(i => i.HasAlg);
        return $"총 {items.Count}개 (원음 있음 {nonEmpty}, 표시 {shown}) / alg {algOk} / 원음 {size / 1024.0 / 1024 / 1024:F1} GB";
    }

    private static string SdSummaryOf(ExtractTabViewModel tab)
    {
        var items = tab.Items;
        int nonEmpty = items.Count(i => i.WavCount > 0);
        int shown = items.Count(tab.IsVisible);
        long size = items.Where(i => i.WavCount > 0).Sum(i => i.WavTotalBytes);
        int spsOk = items.Count(i => i.HasSpsList);
        int evtOk = items.Count(i => i.HasEventList);
        int algOk = items.Count(i => i.HasAlg);
        int totalEvt = items.Sum(i => i.LstEventCount);
        int totalSeg = items.Sum(i => i.LstSegmentCount);
        return $"총 {items.Count}개 *.sd (원음 있음 {nonEmpty}, 표시 {shown}) / SPS {spsOk} / 이벤트 {evtOk} / alg {algOk}" +
               $" / 이벤트 합 {totalEvt} / 세그먼트 합 {totalSeg} / 원음 {size / 1024.0 / 1024 / 1024:F1} GB";
    }

    /// <summary>두 탭에서 선택된 항목 전부.</summary>
    private List<ExtractItem> SelectedItems()
        => Nb.Items.Where(i => i.IsSelected).Concat(Sd.Items.Where(i => i.IsSelected)).ToList();

    /// <summary>선택/이관 가능 건수와 선택 원음 총용량을 다시 센다.</summary>
    private void UpdateMigTargetInfo()
    {
        int nbSel = Nb.Items.Count(i => i.IsSelected);
        int sdSel = Sd.Items.Count(i => i.IsSelected);
        int nbReady = Nb.Items.Count(i => i.IsReady);
        int sdReady = Sd.Items.Count(i => i.IsReady);
        long bytes = Nb.Items.Concat(Sd.Items).Where(i => i.IsSelected).Sum(i => i.WavTotalBytes);

        MigTargetInfo =
            $"협대역 {nbSel}/{nbReady} · 단주기 {sdSel}/{sdReady} 선택"
            + (nbSel + sdSel > 0 ? $"  ({bytes / 1024.0 / 1024:F1} MB)" : "");
    }

    /// <summary>현재 체크 상태로 이관 옵션을 구성한다.</summary>
    /// <param name="dryRun">true면 INSERT 후 롤백하는 시험 실행.</param>
    private ExtractOptions MigOptions(bool dryRun) => new()
    {
        DryRun = dryRun,
        SkipDuplicates = SkipDuplicates,
    };

    /// <summary>선택 항목을 돌려주되, 하나도 없으면 경고하고 null.</summary>
    private List<ExtractItem>? GetTargetsOrWarn()
    {
        var sel = SelectedItems();
        if (sel.Count > 0) return sel;
        _dialogs.ShowWarning(
            "선택된 항목이 없습니다.\n\n협대역·단주기 탭에서 [대상] 열을 체크하세요.\n" +
            "(필수 파일이 없는 항목은 선택할 수 없습니다)",
            "이관");
        return null;
    }

    /// <summary>선택 항목을 사전 점검(중복·필수 파일·DB 상태 등)하고 결과를 보여 준다.</summary>
    private async Task PreflightAsync()
    {
        if (GetTargetsOrWarn() is not { } sel) return;
        if (await CheckAsync(sel) is not { } rep) return;

        ProgressText = rep.CanProceed ? "사전 점검 통과" : "사전 점검 실패";
        var body = (rep.CanProceed ? "✅ 진행 가능합니다.\n\n" : "❌ 문제가 있어 진행할 수 없습니다.\n\n") + rep.ToText();
        if (!rep.CanProceed) _dialogs.ShowError(body, "사전 점검 결과");
        else if (rep.Warnings.Count > 0) _dialogs.ShowWarning(body, "사전 점검 결과");
        else _dialogs.ShowInfo(body, "사전 점검 결과");
    }

    /// <summary>사전 점검을 돌린다. 오류면 알리고 null.</summary>
    private async Task<ExtractPreflight?> CheckAsync(List<ExtractItem> sel)
    {
        ProgressText = "사전 점검 중...";
        try
        {
            return await ExtractPreflightChecker.CheckAsync(Session.TargetConn.Trim(), sel, MigOptions(false));
        }
        catch (Exception ex)
        {
            ProgressText = "사전 점검 오류";
            _dialogs.ShowError(ExceptionText.Describe(ex), "사전 점검 오류");
            return null;
        }
    }

    /// <summary>확인받은 뒤 INSERT 후 롤백하는 방식으로 이관을 예행한다.</summary>
    private async Task DryRunAsync()
    {
        if (GetTargetsOrWarn() is not { } sel) return;

        var msg = $"선택된 {sel.Count}건으로 시험 실행합니다.\n\n" +
                  "실제 INSERT 를 수행한 뒤 롤백하므로 DB에는 반영되지 않습니다.\n\n계속하시겠습니까?";
        if (!_dialogs.ConfirmOkCancel(msg, "시험 실행", warning: false)) return;

        await RunMigrationAsync(sel, dryRun: true);
    }

    /// <summary>사전 점검을 통과하고 대상 요약을 확인받았을 때만 실제 이관(DB 반영)을 한다.</summary>
    private async Task RunAsync()
    {
        if (GetTargetsOrWarn() is not { } sel) return;
        if (await CheckAsync(sel) is not { } rep) return;

        if (!rep.CanProceed)
        {
            ProgressText = "사전 점검 실패";
            _dialogs.ShowError("❌ 사전 점검을 통과하지 못해 중단합니다.\n\n" + rep.ToText(), "중단");
            return;
        }

        int nb = sel.Count(i => i.Kind == ExtractKind.NarrowBand);
        int sd = sel.Count(i => i.Kind == ExtractKind.ShortPeriod);
        var msg = $"선택된 {sel.Count}건을 실제로 이관합니다.\n\n" +
                  $"  • 협대역 {nb}건 → PREC_SRC_SIG + PREC_SRC_NB_SIG\n" +
                  $"  • 단주기 {sd}건 → PREC_SRC_SIG + PREC_SRC_SS_SIG_EVENT/SEGMENT\n" +
                  $"  • WAV → EXTRACT_DATA_STORE\n\n" +
                  "── 사전 점검 ──\n" + rep.ToText() +
                  "\n이 작업은 DB에 실제로 반영됩니다.\n계속하시겠습니까?";
        if (!_dialogs.ConfirmOkCancel(msg, "실행 확인"))
        {
            ProgressText = "취소됨";
            return;
        }

        await RunMigrationAsync(sel, dryRun: false);
    }

    /// <summary>
    /// 진행 중인 이관/시험 실행에 취소를 요청한다.
    /// finally 의 Dispose 와 겹칠 수 있어 ObjectDisposedException 을 흡수한다.
    /// </summary>
    private void Cancel()
    {
        try { _migCts?.Cancel(); }
        catch (ObjectDisposedException) { /* 이미 끝난 실행 — 무시 */ }
    }

    /// <summary>
    /// 이관/시험 실행의 공통 실행부: 항목 상태 초기화 → 실행 → 집계 · 로그 · 결과 안내 → 정리.
    /// </summary>
    /// <param name="sel">이관 대상 항목.</param>
    /// <param name="dryRun">true면 롤백되는 시험 실행, false면 실제 반영.</param>
    private async Task RunMigrationAsync(List<ExtractItem> sel, bool dryRun)
    {
        // [찾기:재진입가드] 실행 중 재클릭 방지. 없으면 같은 항목이 동시에 두 번 이관돼
        // 양쪽 다 중복검사를 통과한 뒤 중복 INSERT 되고, _migCts 가 덮어써져 첫 실행은 취소도 안 된다.
        if (_migCts != null) return;
        _migCts = new CancellationTokenSource();
        CommandManager.InvalidateRequerySuggested();
        ProgressValue = 0;
        ProgressPercent = "0 %";
        ProgressText = dryRun ? "시험 실행 시작..." : "이관 시작...";
        foreach (var it in sel) ResetRunState(it);

        var progress = new Progress<ExtractProgress>(p =>
        {
            if (p.Total > 0)
            {
                double pct = 100.0 * p.Done / p.Total;
                ProgressValue = pct;
                ProgressPercent = $"{pct:F0} %";
            }
            ProgressText = $"[{p.Done}/{p.Total}] {p.CurrentItem} — {p.Phase}";
        });

        try
        {
            await ExtractMigrationExecutor.RunAsync(
                Session.TargetConn.Trim(), sel, progress, _migCts.Token, MigOptions(dryRun));
            ReportResult(sel, dryRun);
        }
        catch (OperationCanceledException)
        {
            ProgressText = "취소됨";
        }
        catch (Exception ex)
        {
            ProgressText = "오류: " + ex.Message;
            _dialogs.ShowError(ExceptionText.Describe(ex), "이관 오류");
        }
        finally
        {
            var cts = _migCts;
            _migCts = null;          // 먼저 비워 취소 명령이 폐기된 CTS 를 건드리지 않게 한다
            cts?.Dispose();
            CommandManager.InvalidateRequerySuggested();
            UpdateMigTargetInfo();
        }
    }

    private static void ResetRunState(ExtractItem it)
    {
        it.MigStatus = "대기";
        it.MigError = "";
        it.MigSigId = null;
        it.MigSupplementCount = 0;
        it.MigDataStoreCount = 0;
        it.MigDetailCount = 0;
    }

    /// <summary>성공/실패/건너뜀을 집계해 로그로 남기고 결과를 알린다.</summary>
    private void ReportResult(List<ExtractItem> sel, bool dryRun)
    {
        int ok      = sel.Count(i => i.MigStatus is "완료" or "시험완료");
        int fail    = sel.Count(i => i.MigStatus == "실패");
        int skipped = sel.Count(i => i.MigStatus == "건너뜀");

        var label = dryRun ? "시험 실행" : "이관";
        ExtractRunLog.Write(label, sel, ok, fail, skipped);
        ProgressValue = 100;
        ProgressPercent = "100 %";
        ProgressText = $"{label} 완료 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped}";

        var body = $"{label} 완료\n\n성공: {ok}건\n실패: {fail}건\n건너뜀: {skipped}건";
        if (dryRun) body += "\n\n※ 모두 롤백되어 DB에는 반영되지 않았습니다.";
        if (fail > 0) body += "\n\n실패 사유는 그리드의 [이관 결과] 열을 확인하세요.";

        if (fail > 0) _dialogs.ShowWarning(body, "결과");
        else _dialogs.ShowInfo(body, "결과");
    }
}
