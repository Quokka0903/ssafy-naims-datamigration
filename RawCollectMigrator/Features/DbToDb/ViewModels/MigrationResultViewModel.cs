using System.Diagnostics.CodeAnalysis;
using System.Collections.ObjectModel;
using System.Data;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.DbToDb.Views;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>
/// 이관 결과 창: 전체 요약(검산) · 테이블별 좌우 대조 탭 · 레코드 매칭 탭 · 레코드 미리보기.
/// 두 표의 셀 강조 · 스크롤 동기화 · 행 펼침 같은 순수 화면 동작은 창 코드비하인드에 있다.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "미리보기 취소 토큰은 다음 미리보기가 시작될 때 앞의 것을 취소만 한다(진행 중 조회가 그 토큰을 계속 쓰므로 폐기하지 않는다. 타이머 없는 토큰이라 붙들린 자원이 없다).")]
public sealed class MigrationResultViewModel : DialogViewModel
{
    private static readonly int[] RowLimits = { 50, 100, 300, 500 };

    private readonly MigrationReport _report;
    private readonly DbToDbOptions _opt;
    private readonly IDialogService _dialogs;
    private readonly Action<string, long, string, long> _openPreview;
    private readonly ResultTabLoader _loader;
    private ResultTabItem? _selectedTab;
    private int _rowLimitIndex = 1;
    private ResultTabItem? _selectedMatchTable;
    private int _matchModeIndex;
    private int _matchFilterIndex;
    private DataView? _matchView;
    private string _matchTitle = "";
    private string _matchSummary = "테이블을 고르면 레코드 단위로 대조합니다.";
    private string _matchSrcHead = "📤 소스";
    private string _matchTgtHead = "📥 타겟";
    private CancellationTokenSource? _previewCts;

    /// <param name="report">이관 보고서.</param>
    /// <param name="opt">소스 · 타겟 접속 정보.</param>
    /// <param name="dialogs">메시지 · 파일 저장 창구.</param>
    /// <param name="openPreview">레코드 미리보기 창을 연다(소스표, 소스 PK, 타겟표, 타겟 RECORD_ID).</param>
    public MigrationResultViewModel(MigrationReport report, DbToDbOptions opt, IDialogService dialogs,
                                    Action<string, long, string, long> openPreview)
    {
        _report = report;
        _opt = opt;
        _dialogs = dialogs;
        _openPreview = openPreview;
        _loader = new ResultTabLoader(opt);

        // [찾기:트리정렬] 탭은 <테이블 트리 순>으로 늘어놓는다.
        foreach (var t in TableTreeOrder.OrderByTree(report.Tables)) Tabs.Add(new ResultTabItem(t));
        HeaderTotals =
            $"대상 {report.Tables.Count}개 테이블  ·  적재 {report.TotalInserted:N0} / 재사용 {report.TotalReused:N0}" +
            $" / 건너뜀 {report.TotalSkipped:N0} / 오류 {report.TotalErrors:N0}   ({DateTime.Now:yyyy-MM-dd HH:mm} 커밋)";
        foreach (var t in report.Tables) Overview.Add(new OverviewRow(t));
        (OverviewTotals, OverviewCheck) = BuildOverviewTexts(report);

        // 레코드 매칭 탭: 짝이 기록된 테이블만 고를 수 있게 한다(빈 표를 보여주지 않으려고).
        MatchTables = Tabs.Where(t => t.Result.IdPairs.Count > 0).ToList();
        if (MatchTables.Count == 0)
            _matchSummary = "(소스 PK → 타겟 RECORD_ID) 짝이 기록된 테이블이 없습니다 — 대조할 레코드가 없습니다.";

        RefreshOverviewCommand = new AsyncRelayCommand(RefreshOverviewTargetCountsAsync);
        ExportOverviewCommand = new RelayCommand(ExportOverviewCsv);
        ReloadMatchCommand = new AsyncRelayCommand(LoadMatchAsync);
        ExportMatchCommand = new RelayCommand(ExportMatch);
        CloseCommand = new RelayCommand(() => Close(null));
    }

    public string HeaderTotals { get; }
    public ObservableCollection<ResultTabItem> Tabs { get; } = new();
    public ObservableCollection<OverviewRow> Overview { get; } = new();
    public string OverviewTotals { get; }
    public string OverviewCheck { get; }

    public ResultTabItem? SelectedTab
    {
        get => _selectedTab;
        set { if (SetProperty(ref _selectedTab, value)) _ = LoadSelectedTabAsync(); }
    }

    /// <summary>대조 행 상한 콤보(50 · 100 · 300 · 500). 바꾸면 모든 탭을 다시 읽게 한다.</summary>
    public int RowLimitIndex
    {
        get => _rowLimitIndex;
        set { if (SetProperty(ref _rowLimitIndex, value)) _ = ReloadAllTabsAsync(); }
    }

    private int RowLimit => _rowLimitIndex >= 0 && _rowLimitIndex < RowLimits.Length ? RowLimits[_rowLimitIndex] : 100;

    public IReadOnlyList<ResultTabItem> MatchTables { get; }

    public ResultTabItem? SelectedMatchTable
    {
        get => _selectedMatchTable;
        set { if (SetProperty(ref _selectedMatchTable, value)) _ = LoadMatchAsync(); }
    }

    /// <summary>0 = 이번 실행 기록(정확) · 1 = DB 간 데이터 비교.</summary>
    public int MatchModeIndex
    {
        get => _matchModeIndex;
        set { if (SetProperty(ref _matchModeIndex, value)) _ = LoadMatchAsync(); }
    }

    /// <summary>0 = 전체 · 1 = 문제만 · 2 = 일치만.</summary>
    public int MatchFilterIndex
    {
        get => _matchFilterIndex;
        set { if (SetProperty(ref _matchFilterIndex, value)) ApplyMatchFilter(); }
    }

    /// <summary>두 매칭 표가 함께 보는 같은 DataView — 그래야 n번째 줄끼리 반드시 짝이 된다.</summary>
    public DataView? MatchView { get => _matchView; private set => SetProperty(ref _matchView, value); }
    public string MatchSummary { get => _matchSummary; private set => SetProperty(ref _matchSummary, value); }
    public string MatchSrcHead { get => _matchSrcHead; private set => SetProperty(ref _matchSrcHead, value); }
    public string MatchTgtHead { get => _matchTgtHead; private set => SetProperty(ref _matchTgtHead, value); }

    /// <summary>행 아래 인라인 미리보기(소스 · 타겟).</summary>
    public ObservableCollection<RecordPreviewBuilder.PanelItem> SrcPreview { get; } = new();
    public ObservableCollection<RecordPreviewBuilder.PanelItem> TgtPreview { get; } = new();

    public ICommand RefreshOverviewCommand { get; }
    public ICommand ExportOverviewCommand { get; }
    public ICommand ReloadMatchCommand { get; }
    public ICommand ExportMatchCommand { get; }
    public ICommand CloseCommand { get; }

    /// <summary>창이 뜬 직후: 첫 탭 · 첫 매칭 표를 고르고 요약의 타겟 행수를 채운다.</summary>
    public async Task InitializeAsync()
    {
        if (Tabs.Count > 0) SelectedTab = Tabs[0];
        if (MatchTables.Count > 0) SelectedMatchTable = MatchTables[0];
        await RefreshOverviewTargetCountsAsync();
    }

    // ══════════ 전체 요약(Overview) ══════════

    private static (string Totals, string Check) BuildOverviewTexts(MigrationReport report)
    {
        var rows = report.Tables.Select(t => new OverviewRow(t)).ToList();
        int okCnt = rows.Count(r => r.StateKey == "Ok");
        int misCnt = rows.Count(r => r.StateKey == "Mismatch");
        int errCnt = rows.Count(r => r.StateKey == "Error");
        int blkCnt = rows.Count(r => r.StateKey == "Blocked");
        int srcTotal = report.Tables.Sum(t => t.SourceRows);
        int derived = report.Tables.Sum(t => t.DerivedChildren);

        string totals =
            $"대상 {report.Tables.Count}개 테이블  ·  소스 {srcTotal:N0}행  →  " +
            $"적재 {report.TotalInserted:N0} / 재사용 {report.TotalReused:N0} / 건너뜀 {report.TotalSkipped:N0}" +
            (derived > 0 ? $" / 산출자식 {derived:N0}" : "") +
            $" / 오류 {report.TotalErrors:N0}";
        string check =
            $"검산 일치 {okCnt} · 불일치 {misCnt} · 오류 {errCnt} · 차단 {blkCnt}" +
            (misCnt + errCnt + blkCnt == 0
                ? "   ✅ 모든 테이블이 검산을 통과했습니다."
                : "   ⚠ 색이 표시된 행을 확인하세요(불일치=주황, 오류=빨강).");
        return (totals, check);
    }

    private async Task RefreshOverviewTargetCountsAsync()
    {
        foreach (var r in Overview)
        {
            if (r.StateKey == "Blocked") continue;
            try
            {
                var n = await TableInspector.TryGetRowCountAsync(
                    DbProviderKind.MsSql, DbConnectionMode.Direct, _opt.TargetConnStr, r.Target);
                r.SetTargetNow(n);
            }
            catch { /* 요약 보조 정보 — 실패해도 창을 막지 않는다 */ }
        }
    }

    private void ExportOverviewCsv()
    {
        try
        {
            var path = _dialogs.PickSaveFile("이관 요약 CSV 저장", "CSV 파일 (*.csv)|*.csv",
                                             $"이관요약_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            if (path == null) return;
            ResultExport.WriteOverviewCsv(path, Overview);
            _dialogs.ShowInfo("저장했습니다.\n\n" + path, "CSV 내보내기");
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("CSV 저장 실패\n\n" + ex.Message, "CSV 내보내기");
        }
    }

    // ══════════ 탭 로드 ══════════

    private async Task LoadSelectedTabAsync()
    {
        if (SelectedTab is not { Loaded: false } tab) return;
        tab.Loaded = true;
        await _loader.LoadAsync(tab, RowLimit);
    }

    private async Task ReloadAllTabsAsync()
    {
        foreach (var t in Tabs) t.Loaded = false;
        await LoadSelectedTabAsync();
    }

    // ══════════ 레코드 매칭 탭 ══════════
    // [찾기:레코드매칭]

    private async Task LoadMatchAsync()
    {
        if (SelectedMatchTable is not { } tab) return;
        var r = tab.Result;

        MatchView = null;
        MatchSummary = $"{r.Source} → {r.Target} 레코드 대조 중…";
        try
        {
            var plan = MigrationPlan.Defaults()
                .FirstOrDefault(p => p.SourceTable.Equals(r.Source, StringComparison.OrdinalIgnoreCase));
            var crypto = await _loader.CryptoForAsync(r.Source);

            var res = MatchModeIndex == 1
                ? await RecordMatchBuilder.BuildByKeyAsync(r, plan, _opt, crypto, RowLimit)
                : await RecordMatchBuilder.BuildAsync(r, plan, _opt, TranslateFk, crypto, RowLimit);

            if (res.Table.Columns.Count == 0)
            {
                MatchSummary = res.Summary;
                return;
            }

            _matchTitle = $"{r.Source}__{r.Target}";
            MatchView = res.Table.DefaultView;
            MatchSrcHead = $"📤 소스 — {r.Source}";
            MatchTgtHead = $"📥 타겟 — {r.Target}";
            ApplyMatchFilter();

            MatchSummary = $"{r.Source} → {r.Target}   |   {res.Summary}" +
                (res.Mismatched > 0
                    ? "   ⚠ '차이' 열에 어긋난 필드가 적혀 있습니다."
                    : res.Unknown > 0 ? "   · 확인불가는 부모 짝이 없거나 한쪽 행이 사라진 경우입니다." : "");
        }
        catch (Exception ex)
        {
            MatchSummary = "레코드 매칭 실패: " + ex.Message;
        }
    }

    private long? TranslateFk(string parentSourceTable, long sourceId)
    {
        foreach (var t in _report.Tables)
        {
            if (!t.Source.Equals(parentSourceTable, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (src, tgt) in t.IdPairs)
                if (src == sourceId) return tgt;
        }
        return null;
    }

    /// <summary>
    /// '문제만' 은 특정 판정값 하나가 아니라 "일치가 아닌 전부" 다 —
    /// 판정 종류는 방식(실행기록/자연키)마다 다른데, 사람이 보고 싶은 건 언제나 "일치 아닌 것"이다.
    /// </summary>
    private void ApplyMatchFilter()
    {
        if (MatchView == null) return;
        var col = RecordMatchBuilder.ColVerdict;
        MatchView.RowFilter = MatchFilterIndex switch
        {
            1 => $"[{col}] <> '{RecordMatchBuilder.VerdictOk}'",
            2 => $"[{col}] =  '{RecordMatchBuilder.VerdictOk}'",
            _ => "",
        };
    }

    private void ExportMatch()
    {
        if (MatchView == null) { _dialogs.ShowInfo("저장할 매칭표가 없습니다.", ""); return; }
        try
        {
            var path = _dialogs.PickSaveFile("레코드 매칭표 저장", "TSV 파일 (*.tsv)|*.tsv",
                $"07_record_match_{_matchTitle}_{DateTime.Now:yyyyMMdd_HHmmss}.tsv");
            if (path == null) return;
            ResultExport.WriteMatchTsv(path, MatchView);
            _dialogs.ShowInfo($"저장했습니다 ({MatchView.Count:N0}행)\n{path}", "");
        }
        catch (Exception ex)
        {
            _dialogs.ShowInfo("저장 실패: " + ex.Message, "");
        }
    }

    // ══════════ 레코드 미리보기 ══════════
    // [찾기:미리보기]

    /// <summary>매칭표 한 줄의 레코드를 미리보기 창으로 연다.</summary>
    public void PreviewMatchRow(DataRowView? v)
    {
        if (v == null) { _dialogs.ShowInfo("미리보기할 행의 셀을 먼저 클릭하세요.", ""); return; }

        long srcPk = FindLong(v, "소스 ");
        long tgtId = FindLong(v, "타겟 RECORD_ID");
        if (SelectedMatchTable is not { } tab) { _dialogs.ShowInfo("테이블을 먼저 고르세요.", ""); return; }
        if (srcPk <= 0)
        { _dialogs.ShowInfo("이 행에서 소스 PK 를 읽지 못했습니다(자연키 대조 모드일 수 있습니다).", ""); return; }
        _openPreview(tab.Result.Source, srcPk, tab.Result.Target, tgtId);
    }

    /// <summary>대조 탭의 n번째 줄(짝 순서)을 미리보기 창으로 연다.</summary>
    public void PreviewPairAt(int idx)
    {
        if (SelectedTab is not { } tab) { _dialogs.ShowInfo("테이블을 먼저 고르세요.", ""); return; }
        if (idx < 0) { _dialogs.ShowInfo("미리보기할 행의 셀을 먼저 클릭하세요.", ""); return; }

        var pairs = tab.Result.IdPairs;
        if (idx >= pairs.Count)
        {
            _dialogs.ShowInfo($"이 행에는 (소스 PK → 타겟 RECORD_ID) 짝이 기록되지 않았습니다.\n" +
                          $"표시 {idx + 1}번째 / 짝 {pairs.Count}건", "");
            return;
        }
        var (src, tgt) = pairs[idx];
        _openPreview(tab.Result.Source, src, tab.Result.Target, tgt);
    }

    /// <summary>인라인 미리보기를 비운다.</summary>
    public void ClearPreview()
    {
        SrcPreview.Clear();
        TgtPreview.Clear();
    }

    /// <summary>대조 탭 n번째 줄의 그림을 행 아래에 펼쳐 보여 준다(앞선 조회는 취소).</summary>
    public async Task LoadInlinePreviewAsync(int idx)
    {
        if (SelectedTab is not { } tab) return;
        var pairs = tab.Result.IdPairs;

        _previewCts?.Cancel();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        ClearPreview();
        if (!RecordPreviewBuilder.Supports(tab.Result.Source))
        {
            SrcPreview.Add(new RecordPreviewBuilder.PanelItem
            { Title = "미리보기 없음", Caption = $"{tab.Result.Source} 은 전시할 바이너리 자료가 없는 표입니다." });
            return;
        }
        if (idx >= pairs.Count)
        {
            SrcPreview.Add(new RecordPreviewBuilder.PanelItem
            { Title = "짝 없음", Caption = $"이 행에는 (소스 PK → 타겟 RECORD_ID) 짝이 기록되지 않았습니다 (짝 {pairs.Count}건)." });
            return;
        }

        var (srcPk, tgtId) = pairs[idx];
        SrcPreview.Add(new RecordPreviewBuilder.PanelItem
        { Title = "읽는 중…", Caption = $"소스 #{srcPk} → 타겟 #{tgtId}" });
        await FillInlinePreviewAsync(tab, srcPk, tgtId, ct);
    }

    private async Task FillInlinePreviewAsync(ResultTabItem tab, long srcPk, long tgtId, CancellationToken ct)
    {
        try
        {
            var res = await RecordPreviewBuilder.BuildAsync(
                _opt, tab.Result.Source, srcPk, tab.Result.Target, tgtId, ct);
            if (ct.IsCancellationRequested) return;

            SrcPreview.Clear();
            foreach (var p in res.Source) SrcPreview.Add(p);
            foreach (var p in res.Target) TgtPreview.Add(p);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SrcPreview.Clear();
            SrcPreview.Add(new RecordPreviewBuilder.PanelItem
            { Title = "미리보기 실패", Caption = "", Error = ex.Message });
        }
    }

    private static long FindLong(DataRowView v, string columnPrefix)
    {
        foreach (DataColumn c in v.Row.Table.Columns)
        {
            if (!c.ColumnName.StartsWith(columnPrefix, StringComparison.Ordinal)) continue;
            var raw = v[c.ColumnName];
            if (raw is null or DBNull) return 0;
            return long.TryParse(Convert.ToString(raw), out var n) ? n : 0;
        }
        return 0;
    }
}
