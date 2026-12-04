using System.Diagnostics.CodeAnalysis;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.Collection.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.Collection.ViewModels;

/// <summary>
/// 수집 원음 자료 → RAW_COLLECT_SIG / RAW_COLLECT_SUPPLEMENT / RAW_SCHANNEL_INFO 이관 화면.
/// 임무폴더를 스캔해 고른 것을 사전 점검 · 시험 실행(INSERT 후 롤백) · 실제 이관한다.
/// 적재 대상의 단일 원본은 <see cref="AppSession"/>(시작 화면)이다.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "취소 토큰은 실행 한 번마다 만들고 그 실행의 finally 에서 정리한다(실행 사이에는 null).")]
public sealed class CollectionViewModel : ObservableObject
{
    /// <summary>폴더 고르기 창의 기본 시작 위치(경로가 아직 없을 때).</summary>
    private const string DefaultPickRoot = @"\\192.168.111.165\naims_share\MSU";

    private readonly IDialogService _dialogs;
    /// <summary>실행/시험 실행 중 취소 요청을 전달하는 토큰 소스. 실행 중이 아니면 null.</summary>
    private CancellationTokenSource? _cts;
    /// <summary>폴더 스캔 진행 중 여부 — 스캔 중 재클릭에 의한 중복 스캔을 막는다.</summary>
    private bool _scanning;
    private string _path = "";
    private bool _includeEmpty;
    private bool _skipDuplicates = true;
    private string _summary = "대기";
    private string _progressText = "대기";
    private double _progressValue;
    private string _progressPercent = "0 %";

    /// <param name="dialogs">메시지 · 폴더 고르기 창구.</param>
    public CollectionViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is CollectionRow r && IsVisible(r);
        _path = Session.CollectRawRoot;

        PickFolderCommand = new RelayCommand(PickFolder);
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !_scanning && _cts == null);
        SelectAllCommand = new RelayCommand(SelectAll);
        DeselectAllCommand = new RelayCommand(DeselectAll);
        PreflightCommand = new AsyncRelayCommand(PreflightAsync, () => _cts == null);
        DryRunCommand = new AsyncRelayCommand(DryRunAsync, () => _cts == null);
        RunCommand = new AsyncRelayCommand(RunAsync, () => _cts == null);
        CancelCommand = new RelayCommand(Cancel);
    }

    /// <summary>접속·경로의 단일 원본.</summary>
    private static AppSession Session => AppSession.Current;

    /// <summary>스캔 결과 원본.</summary>
    public ObservableCollection<CollectionRow> Rows { get; } = new();

    /// <summary>빈 폴더 필터를 건 표시용 뷰(그리드가 바인딩한다).</summary>
    public ICollectionView View { get; }

    public ICommand PickFolderCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand DeselectAllCommand { get; }
    public ICommand PreflightCommand { get; }
    public ICommand DryRunCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>이관/시험 실행 중인지(실행 중에는 연결 설정으로 돌아갈 수 없다).</summary>
    public bool IsRunning => _cts != null;

    /// <summary>수집원음 루트 경로. 이 탭에서 바꿔도 단일 원본이 갱신된다.</summary>
    public string Path
    {
        get => _path;
        set
        {
            if (SetProperty(ref _path, value)) Session.CollectRawRoot = value.Trim();
        }
    }

    /// <summary>WAV(SCHANNEL_INFO)가 하나도 없는 임무폴더도 보일지. 기본은 숨김.</summary>
    public bool IncludeEmpty
    {
        get => _includeEmpty;
        set
        {
            if (!SetProperty(ref _includeEmpty, value)) return;
            View.Refresh();
            UpdateSummary();
        }
    }

    /// <summary>RAW_SIG_NAME 이 이미 있는 임무폴더는 이관하지 않는다.</summary>
    public bool SkipDuplicates { get => _skipDuplicates; set => SetProperty(ref _skipDuplicates, value); }

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }
    public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }
    public string ProgressPercent { get => _progressPercent; private set => SetProperty(ref _progressPercent, value); }

    /// <summary>작업 화면에 들어올 때 경로를 단일 원본에서 다시 읽는다.</summary>
    public void SyncPathFromSession()
    {
        _path = Session.CollectRawRoot;
        OnPropertyChanged(nameof(Path));
    }

    /// <summary>[찾기:자동스캔] 진입 직후 경로가 있으면 스캔해 둔다.</summary>
    public async Task AutoScanAsync()
    {
        if (Directory.Exists(Path.Trim())) await ScanAsync();
    }

    private bool IsVisible(CollectionRow r) => IncludeEmpty || r.WavCount > 0;

    /// <summary>현재 입력 경로가 유효하면 그곳, 아니면 NAS 공유 경로(MSU)에서 폴더 고르기 창을 연다.</summary>
    private void PickFolder()
    {
        var picked = _dialogs.PickFolder("수집원음자료 루트 폴더 선택", Directory.Exists(Path) ? Path : DefaultPickRoot);
        if (picked != null) Path = picked;
    }

    // [찾기:자동스캔]
    /// <summary>
    /// 입력 경로를 백그라운드에서 스캔(<see cref="CollectionScanner.Scan"/>)해 임무폴더 목록을 채운다.
    /// 파일 IO만 수행하며 DB 변경은 없다.
    /// </summary>
    private async Task ScanAsync()
    {
        if (_scanning) return;   // 스캔 중 재클릭 방지 (중복 스캔·행 이중 적재 방지)

        var path = Path.Trim();
        if (!Directory.Exists(path))
        {
            _dialogs.ShowWarning("경로가 존재하지 않습니다:\n" + path, "스캔");
            return;
        }

        _scanning = true;
        ProgressText = "스캔 중...";
        Summary = "스캔 중";
        Rows.Clear();

        try
        {
            var rows = await Task.Run(() => CollectionScanner.Scan(path));
            foreach (var r in rows) Rows.Add(r);
            View.Refresh();
            UpdateSummary();
            ProgressText = $"스캔 완료 — {rows.Count}개 임무폴더";
        }
        catch (Exception ex)
        {
            ProgressText = $"스캔 오류: {ex.Message}";
            _dialogs.ShowError(ex.Message, "스캔 오류");
        }
        finally
        {
            _scanning = false;
        }
    }

    /// <summary>선택 가능한(<see cref="CollectionRow.CanBeSelected"/>) 모든 행을 선택한다.</summary>
    private void SelectAll()
    {
        foreach (var r in Rows.Where(r => r.CanBeSelected)) r.IsSelected = true;
        UpdateSummary();
    }

    private void DeselectAll()
    {
        foreach (var r in Rows) r.IsSelected = false;
        UpdateSummary();
    }

    /// <summary>
    /// 요약줄: 전체/표시/선택 건수와, 선택분의 SUPPLEMENT(보조정보.alg 보유)·SCHANNEL_INFO(WAV) 건수 및 총 용량(GB).
    /// </summary>
    private void UpdateSummary()
    {
        int total = Rows.Count;
        int shown = Rows.Count(IsVisible);
        int sel = Rows.Count(r => r.IsSelected);
        int withAlg = Rows.Count(r => r.IsSelected && r.HasSupplementAlg);
        int wavTotal = Rows.Where(r => r.IsSelected).Sum(r => r.WavCount);
        long sizeTotal = Rows.Where(r => r.IsSelected).Sum(r => r.TotalSizeBytes);
        Summary = $"전체 {total} / 표시 {shown} / 선택 {sel} / SUPPLEMENT {withAlg} / SCHANNEL_INFO {wavTotal} / {sizeTotal / 1024.0 / 1024 / 1024:F1} GB";
    }

    /// <summary>선택된 행. 하나도 없으면 경고하고 null.</summary>
    private List<CollectionRow>? GetSelectedOrWarn()
    {
        var selected = Rows.Where(r => r.IsSelected).ToList();
        if (selected.Count > 0) return selected;
        _dialogs.ShowWarning("선택된 폴더가 없습니다.", "마이그레이션");
        return null;
    }

    /// <param name="dryRun">true면 INSERT 후 롤백하는 시험 실행 모드.</param>
    private MigrationOptions CurrentOptions(bool dryRun) => new()
    {
        DryRun = dryRun,
        SkipDuplicates = SkipDuplicates,
    };

    // ── 사전 점검 (DB 변경 없음) ──
    private async Task PreflightAsync()
    {
        if (GetSelectedOrWarn() is not { } selected) return;
        if (await CheckAsync(selected) is not { } rep) return;

        ProgressText = rep.CanProceed ? "사전 점검 통과" : "사전 점검 실패";
        var body = (rep.CanProceed ? "✅ 진행 가능합니다.\n\n" : "❌ 문제가 있어 진행할 수 없습니다.\n\n") + rep.ToText();
        if (!rep.CanProceed) _dialogs.ShowError(body, "사전 점검 결과");
        else if (rep.Warnings.Count > 0) _dialogs.ShowWarning(body, "사전 점검 결과");
        else _dialogs.ShowInfo(body, "사전 점검 결과");
    }

    /// <summary>사전 점검을 돌린다. 오류면 알리고 null.</summary>
    private async Task<PreflightReport?> CheckAsync(List<CollectionRow> selected)
    {
        ProgressText = "사전 점검 중...";
        try
        {
            return await MigrationExecutor.PreflightAsync(Session.TargetConn, selected, CurrentOptions(false));
        }
        catch (Exception ex)
        {
            ProgressText = "사전 점검 오류";
            _dialogs.ShowError(ex.Message, "사전 점검 오류");
            return null;
        }
    }

    // ── 시험 실행 (INSERT 후 롤백) ──
    /// <summary>실제 INSERT 를 수행한 뒤 트랜잭션을 롤백한다. 스키마 불일치·제약 위반을 미리 잡는 용도.</summary>
    private async Task DryRunAsync()
    {
        if (GetSelectedOrWarn() is not { } selected) return;

        var msg = $"선택된 {selected.Count}개 폴더로 시험 실행합니다.\n\n" +
                  "실제 INSERT 를 수행한 뒤 트랜잭션을 롤백하므로 DB에는 반영되지 않습니다.\n" +
                  "스키마 불일치·제약 위반을 미리 잡을 수 있습니다.\n\n계속하시겠습니까?";
        if (!_dialogs.ConfirmOkCancel(msg, "시험 실행", warning: false)) return;

        await ExecuteAsync(selected, dryRun: true);
    }

    // ── 실제 마이그레이션 ──
    /// <summary>
    /// 실제 이관. 반드시 사전 점검을 먼저 거치고, 통과하면 대상 건수를 요약해 최종 확인을 받은 뒤 커밋한다.
    /// (되돌리려면 수동 삭제 필요)
    /// </summary>
    private async Task RunAsync()
    {
        if (GetSelectedOrWarn() is not { } selected) return;
        if (await CheckAsync(selected) is not { } rep) return;

        if (!rep.CanProceed)
        {
            ProgressText = "사전 점검 실패";
            _dialogs.ShowError("❌ 사전 점검을 통과하지 못해 중단합니다.\n\n" + rep.ToText(), "중단");
            return;
        }

        var msg = $"선택된 {selected.Count}개 폴더를 실제로 이관합니다.\n\n" +
                  $"  • RAW_COLLECT_SIG: {selected.Count}건\n" +
                  $"  • RAW_COLLECT_SUPPLEMENT: {selected.Count(r => r.HasSupplementAlg)}건\n" +
                  $"  • RAW_SCHANNEL_INFO: {selected.Sum(r => r.WavCount)}건\n\n" +
                  "── 사전 점검 ──\n" + rep.ToText() +
                  "\n이 작업은 DB에 실제로 반영되며 되돌리려면 수동 삭제가 필요합니다.\n계속하시겠습니까?";
        if (!_dialogs.ConfirmOkCancel(msg, "실행 확인"))
        {
            ProgressText = "취소됨";
            return;
        }

        await ExecuteAsync(selected, dryRun: false);
    }

    /// <summary>
    /// 실행 공통 루틴: 대상 행 상태 초기화 → 실행(진행률 반영) → 집계 · 안내 → 취소 · 오류 처리 → 정리.
    /// </summary>
    /// <param name="selected">이관 대상 행.</param>
    /// <param name="dryRun">true면 INSERT 후 롤백(시험 실행), false면 실제 커밋.</param>
    private async Task ExecuteAsync(List<CollectionRow> selected, bool dryRun)
    {
        if (_cts != null) return;   // 재진입 방지 — 이미 실행 중이면 _cts 를 덮어쓰지 않는다
        _cts = new CancellationTokenSource();
        CommandManager.InvalidateRequerySuggested();
        ProgressValue = 0;
        ProgressText = dryRun ? "시험 실행 시작..." : "시작...";
        ProgressPercent = "0 %";
        foreach (var r in selected) ResetRunState(r);

        var progress = new Progress<MigrationProgress>(p =>
        {
            if (p.TotalCollections > 0)
            {
                double pct = 100.0 * p.DoneCollections / p.TotalCollections;
                ProgressValue = pct;
                ProgressPercent = $"{pct:F0} %";
            }
            ProgressText = $"[{p.DoneCollections}/{p.TotalCollections}] {p.CurrentFolder} — {p.Phase}";
        });

        // [찾기:수집로그] 어떻게 끝났든(정상·취소·오류) logs/collection_last.log 에 남긴다. 대화상자보다 먼저 —
        //   모달을 열어 둔 채 앱이 죽어도 결과는 남아 있게.
        var label = dryRun ? "시험 실행" : "마이그레이션";
        try
        {
            await MigrationExecutor.RunAsync(
                Session.TargetConn, selected, progress, _cts.Token, CurrentOptions(dryRun));
            CollectionRunLog.Write(label, selected, CollectionRunOutcome.Completed);
            ReportResult(selected, dryRun);
        }
        catch (OperationCanceledException)
        {
            ProgressText = "취소됨";
            CollectionRunLog.Write(label, selected, CollectionRunOutcome.Cancelled);
        }
        catch (Exception ex)
        {
            ProgressText = $"오류: {ex.Message}";
            CollectionRunLog.Write(label, selected, CollectionRunOutcome.Failed, ex.Message);
            _dialogs.ShowError(ex.Message, "마이그레이션 오류");
        }
        finally
        {
            // 취소 명령이 Dispose 된 토큰을 만지지 않도록 null 로 먼저 바꾼 뒤 Dispose 한다.
            var cts = _cts;
            _cts = null;
            cts?.Dispose();
            CommandManager.InvalidateRequerySuggested();
            UpdateSummary();
        }
    }

    private static void ResetRunState(CollectionRow r)
    {
        r.Status = "대기";
        r.ErrorMessage = "";
        r.InsertedCollectSigId = null;
        r.InsertedSupplementCount = 0;
        r.InsertedSchannelCount = 0;
    }

    private void ReportResult(List<CollectionRow> selected, bool dryRun)
    {
        int ok      = selected.Count(r => r.Status is "완료" or "시험완료");
        int fail    = selected.Count(r => r.Status == "실패");
        int skipped = selected.Count(r => r.Status == "건너뜀");

        var label = dryRun ? "시험 실행" : "마이그레이션";
        ProgressText = $"{label} 완료 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped}";
        ProgressValue = 100;
        ProgressPercent = "100 %";

        var body = $"{label} 완료\n\n성공: {ok}건\n실패: {fail}건\n건너뜀: {skipped}건";
        if (dryRun) body += "\n\n※ 모두 롤백되었으므로 DB에는 반영되지 않았습니다.";
        if (fail > 0) body += "\n\n실패 사유는 그리드의 [결과 / 오류] 열을 확인하세요.";

        if (fail > 0) _dialogs.ShowWarning(body, "결과");
        else _dialogs.ShowInfo(body, "결과");
    }

    /// <summary>진행 중인 실행/시험 실행에 취소를 요청한다. 실행 중이 아니면 무시된다.</summary>
    private void Cancel()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { /* 실행 종료 직후 눌린 취소 — 무시 */ }
    }
}
