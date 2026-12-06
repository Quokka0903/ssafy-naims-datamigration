using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:고아해결] [NAIMS-ISSUE:MANUAL-FK]
/// <summary>
/// 부모를 못 찾은 행에 대해 <b>사람이 붙일 부모를 고르거나 버리기로 결정</b>하게 한다.
///
/// 왜 필요한가 — 레거시에는 FK 가 0("참조 없음")이거나 부모가 지워진 채 자식만 남은 행이 있다.
/// 도구가 할 수 있는 선택지는 둘뿐이었다: 조용히 버리거나, "미상" 부모를 지어내거나.
/// 앞은 실제 자료를 잃고(실측: CHARACTERISTICS 8행이 42컬럼 전부 채워진 채 버려짐),
/// 뒤는 타겟에 없던 데이터를 만든다. 어느 쪽도 도구가 정할 일이 아니다.
///
/// 그래서 결정을 사람에게 넘기되, <b>기본값은 '버림'</b> 으로 둔다 —
/// 아무 조작도 하지 않으면 지금까지와 똑같이 동작하고, 살릴 것만 고르면 된다.
/// 잘못 눌러서 엉뚱한 부모에 붙는 것보다 그대로 빠지는 편이 되돌리기 쉽다.
///
/// 결정은 config/manual_fk.json 에 남아 재실행에도 이어진다(<see cref="ManualFkStore"/>).
/// </summary>
public sealed class OrphanResolveViewModel : DialogViewModel
{
    private const string AllTables = "(전체)";

    private readonly MigrationReport _report;
    private readonly OrphanCandidateLoader _loader;
    private readonly IDialogService _dialogs;
    private readonly List<OrphanRow> _all = new();
    private IReadOnlyList<string> _tables = new[] { AllTables };
    private string _selectedTable = AllTables;
    private int _filterIndex;
    private string _header = "";
    private string _summary = "";
    private IReadOnlyList<ParentChoice>? _bulkCandidates;
    private ParentChoice? _bulkParent;

    /// <param name="report">리허설 보고서(테이블별 미해결 FK 기록).</param>
    /// <param name="opt">소스 · 타겟 접속 정보(후보 · 미리보기 조회).</param>
    /// <param name="dialogs">메시지 창구.</param>
    public OrphanResolveViewModel(MigrationReport report, DbToDbOptions opt, IDialogService dialogs)
    {
        _report = report;
        _loader = new OrphanCandidateLoader(opt);
        _dialogs = dialogs;

        BulkAssignCommand = new RelayCommand(BulkAssign);
        BulkDiscardCommand = new RelayCommand(BulkDiscard);
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => { Result = null; Close(false); });
    }

    public ObservableCollection<OrphanRow> Rows { get; } = new();
    public IReadOnlyList<string> Tables { get => _tables; private set => SetProperty(ref _tables, value); }

    public string SelectedTable
    {
        get => _selectedTable;
        set { if (SetProperty(ref _selectedTable, value ?? AllTables)) Refresh(); }
    }

    /// <summary>0 = 전체 · 1 = 버림만 · 2 = 연결만.</summary>
    public int FilterIndex
    {
        get => _filterIndex;
        set { if (SetProperty(ref _filterIndex, value)) Refresh(); }
    }

    public string Header { get => _header; private set => SetProperty(ref _header, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    /// <summary>일괄 연결 콤보 후보 — 지금 보이는 테이블의 후보(부모가 테이블마다 다르므로).</summary>
    public IReadOnlyList<ParentChoice>? BulkCandidates { get => _bulkCandidates; private set => SetProperty(ref _bulkCandidates, value); }
    public ParentChoice? BulkParent { get => _bulkParent; set => SetProperty(ref _bulkParent, value); }

    /// <summary>저장한 결정(결정 키 → 부모 소스 PK, 0 = 버림). 취소하면 null.</summary>
    public Dictionary<string, long>? Result { get; private set; }

    /// <summary>매개변수 = 표의 선택 행(IList).</summary>
    public ICommand BulkAssignCommand { get; }
    /// <summary>매개변수 = 표의 선택 행(IList). 선택이 없으면 보이는 행 전부.</summary>
    public ICommand BulkDiscardCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    /// <summary>고아 행 · 후보 · 미리보기를 읽는다(창이 뜬 뒤 한 번).</summary>
    public async Task LoadAsync()
    {
        Header = "고아 레코드를 읽는 중…";
        try
        {
            await CollectRowsAsync();
            await _loader.FillPreviewsAsync(_all);

            Tables = new[] { AllTables }
                .Concat(_all.Select(r => r.SourceTable).Distinct().OrderBy(x => x)).ToList();
            _selectedTable = AllTables;
            OnPropertyChanged(nameof(SelectedTable));
            Refresh();
        }
        catch (Exception ex)
        {
            Header = "고아 목록 로드 실패: " + ex.Message;
        }
    }

    private async Task CollectRowsAsync()
    {
        // 부모 테이블별 후보 목록은 한 번만 만든다(같은 부모를 여러 테이블이 참조한다).
        var candidateCache = new Dictionary<string, List<ParentChoice>>(StringComparer.OrdinalIgnoreCase);
        var saved = ManualFkStore.Load();

        foreach (var t in _report.Tables)
        {
            foreach (var (srcPk, fkCol, parentTable, rawFk, reason) in t.UnresolvedFks)
            {
                var plan = MigrationPlan.Defaults()
                    .FirstOrDefault(p => p.SourceTable.Equals(parentTable, StringComparison.OrdinalIgnoreCase));
                string parentTarget = plan?.TargetTable ?? "";

                if (!candidateCache.TryGetValue(parentTarget, out var cands))
                {
                    cands = await _loader.BuildCandidatesAsync(parentTarget);
                    candidateCache[parentTarget] = cands;
                }

                var row = new OrphanRow
                {
                    SourceTable = t.Source, TargetTable = t.Target, SourcePk = srcPk,
                    FkColumn = fkCol, ParentTable = parentTable, RawFk = rawFk, Reason = reason,
                    Candidates = cands,
                };
                // 저장된 결정이 있으면 되살린다. 없으면 '버림'(첫 항목).
                long want = saved.TryGetValue(row.Key, out var v) ? v : 0;
                row.Chosen = cands.FirstOrDefault(c => c.RecordId == want) ?? cands[0];
                _all.Add(row);
            }
        }
    }

    private void Refresh()
    {
        Rows.Clear();
        foreach (var r in _all)
        {
            if (SelectedTable != AllTables && r.SourceTable != SelectedTable) continue;
            if (FilterIndex == 1 && !r.IsDiscarded) continue;
            if (FilterIndex == 2 && r.IsDiscarded) continue;
            Rows.Add(r);
        }

        int keep = _all.Count(r => !r.IsDiscarded);
        Header = $"고아 레코드 {_all.Count:N0}건 — 연결 {keep:N0} / 버림 {_all.Count - keep:N0}";
        Summary = _all.GroupBy(r => r.SourceTable)
            .Select(g => $"{g.Key} {g.Count()}건(연결 {g.Count(x => !x.IsDiscarded)})")
            .Aggregate("", (a, b) => a.Length == 0 ? b : a + "  ·  " + b);

        BulkCandidates = Rows.Count > 0 ? Rows[0].Candidates : null;
    }

    private void BulkAssign(object? selectedItems)
    {
        if (BulkParent is not { } pick) { _dialogs.ShowInfo("연결할 부모를 먼저 고르세요.", ""); return; }
        var targets = (selectedItems as IList)?.Cast<OrphanRow>().ToList() ?? new List<OrphanRow>();
        if (targets.Count == 0) { _dialogs.ShowInfo("행을 선택하세요(여러 행 선택 가능).", ""); return; }
        foreach (var r in targets)
            r.Chosen = r.Candidates.FirstOrDefault(c => c.RecordId == pick.RecordId) ?? r.Candidates[0];
        Refresh();
    }

    private void BulkDiscard(object? selectedItems)
    {
        var targets = (selectedItems as IList)?.Cast<OrphanRow>().ToList() ?? new List<OrphanRow>();
        if (targets.Count == 0) targets = Rows.ToList();   // 선택이 없으면 보이는 전체
        foreach (var r in targets) r.Chosen = r.Candidates[0];
        Refresh();
    }

    private void Save()
    {
        // 버림(0)도 함께 저장한다 — "아직 안 정함" 과 "버리기로 정함" 을 구분해야
        // 다음 실행에서 다시 물어볼지 판단할 수 있다.
        var map = _all.ToDictionary(r => r.Key, r => r.Chosen?.RecordId ?? 0);
        try
        {
            ManualFkStore.Save(ManualFkStore.Overlay(ManualFkStore.LoadForUpdate(), map));
        }
        catch (Exception ex)
        {
            _dialogs.ShowInfo("저장 실패: " + ex.Message, "");
            return;
        }
        Result = map;
        Close(true);
    }
}
