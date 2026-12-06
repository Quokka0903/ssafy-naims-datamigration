using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:충돌해결] [NAIMS-ISSUE:IDEMPOTENT-CONFLICT]
/// <summary>
/// 멱등 재실행에서 <b>타겟에 이미 부합하는 행이 있고 값이 다른</b> 건을 사람이 정하게 한다.
///
/// 왜 도구가 정하면 안 되나 — 두 가지가 다 말이 된다.
///   · 소스를 바로잡고 다시 돌리는 중이면 → <b>덮어쓰기</b>가 맞다.
///   · 타겟에서 손봐 둔 것이 있으면      → <b>유지</b>가 맞다. 덮어쓰면 그 손질이 조용히 사라진다.
/// 겉으로는 구별되지 않는다. 지금까지는 도구가 말없이 '유지'를 골라 왔고, 그래서
/// 소스를 고쳐도 재이관이 반영하지 않는다는 사실이 드러나지 않았다.
///
/// 그래서 리허설(Trial)에서 <b>무엇이 달라지는지 먼저 보여 주고</b>, 실제 이관 전에 정하게 한다.
/// 고아 해결·파일 부재 해결과 같은 자리, 같은 방식이다.
/// <b>기본은 '유지'</b> — 아무것도 안 고르면 지금까지와 똑같이 동작한다.
///
/// 결정은 config/manual_conflicts.json 에 남아 재실행에도 이어진다(<see cref="ManualConflictStore"/>).
/// </summary>
public sealed class ConflictResolveViewModel : DialogViewModel
{
    private const string Title = "멱등 충돌 해결";
    private const string AllTables = "전체";

    private readonly IDialogService _dialogs;
    private readonly List<ConflictRow> _all = new();
    private string _selectedTable = AllTables;
    private int _filterIndex;
    private string _summary = "";
    private ConflictRow? _selectedRow;
    private string _detailHead = "선택한 행의 달라지는 값";
    private bool _ready;

    /// <param name="report">리허설 보고서(테이블별 충돌 기록).</param>
    /// <param name="dialogs">메시지 창구.</param>
    public ConflictResolveViewModel(MigrationReport report, IDialogService dialogs)
    {
        _dialogs = dialogs;
        CollectRows(report);
        RestoreSaved();

        Tables = new[] { AllTables }
            .Concat(_all.Select(r => r.SourceTable).Distinct().OrderBy(x => x, StringComparer.Ordinal))
            .ToList();
        Header = $"타겟에 이미 있고 값이 다른 행 {_all.Count:N0}건";

        BulkKeepCommand = new RelayCommand(p => Bulk(p, DbToDbOptions.ConflictDecision.Keep));
        BulkOverwriteCommand = new RelayCommand(p => Bulk(p, DbToDbOptions.ConflictDecision.Overwrite));
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => Close(false));
        _ready = true;
        Refresh();
    }

    public string Header { get; }
    public IReadOnlyList<string> Tables { get; }
    public ObservableCollection<ConflictRow> Rows { get; } = new();
    /// <summary>선택한 행의 달라지는 값.</summary>
    public ObservableCollection<ConflictDiffRow> Diffs { get; } = new();

    public string SelectedTable
    {
        get => _selectedTable;
        set { if (SetProperty(ref _selectedTable, value ?? AllTables)) Refresh(); }
    }

    /// <summary>0 = 전체 · 1 = 유지만 · 2 = 정한 것만.</summary>
    public int FilterIndex
    {
        get => _filterIndex;
        set { if (SetProperty(ref _filterIndex, value)) Refresh(); }
    }

    public ConflictRow? SelectedRow
    {
        get => _selectedRow;
        set { if (SetProperty(ref _selectedRow, value)) ShowDiffs(); }
    }

    public string DetailHead { get => _detailHead; private set => SetProperty(ref _detailHead, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    /// <summary>저장한 결정. 취소하면 null.</summary>
    public IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision>? Result { get; private set; }

    /// <summary>매개변수 = 표의 선택 행(IList). 선택이 없으면 보이는 행 전부.</summary>
    public ICommand BulkKeepCommand { get; }
    public ICommand BulkOverwriteCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    private void CollectRows(MigrationReport report)
    {
        foreach (var t in report.Tables)
            foreach (var c in t.Conflicts)
            {
                var row = new ConflictRow
                {
                    SourceTable = c.SourceTable,
                    SourcePk = c.SourcePk,
                    TargetRecordId = c.TargetRecordId,
                };
                foreach (var (col, tv, sv) in c.Diffs)
                {
                    var d = new ConflictDiffRow { Column = col, TargetValue = tv, SourceValue = sv };
                    // 값을 적으면 그 행의 결정이 자동으로 '새 값 입력' 이 된다 —
                    // 적어 놓고 결정을 안 바꿔서 아무 일도 안 일어나는 실수를 막는다.
                    d.Changed = () =>
                    {
                        if (d.NewValue.Length > 0) row.Action = DbToDbOptions.ConflictDecision.NewValue;
                        Refresh();
                    };
                    row.Diffs.Add(d);
                }
                _all.Add(row);
            }
    }

    private void RestoreSaved()
    {
        var saved = ManualConflictStore.Load();
        foreach (var r in _all)
            if (saved.TryGetValue(r.Key, out var d))
            {
                r.Action = d.Action;
                if (d.Values is { } vals)
                    foreach (var diff in r.Diffs)
                        if (vals.TryGetValue(diff.Column, out var v)) diff.NewValue = v;
            }
    }

    private void Refresh()
    {
        // 생성 중(되살리기 단계)에 새 값 콜백이 부를 수 있다 — 준비되기 전이면 건너뛴다.
        if (!_ready) return;

        string table = SelectedTable == AllTables ? "" : SelectedTable;
        var keep = SelectedRow;
        Rows.Clear();
        foreach (var r in _all)
        {
            if (table.Length > 0 && r.SourceTable != table) continue;
            bool decided = r.Action != DbToDbOptions.ConflictDecision.Keep;
            if (FilterIndex == 1 && decided) continue;
            if (FilterIndex == 2 && !decided) continue;
            Rows.Add(r);
        }
        if (keep != null && Rows.Contains(keep)) SelectedRow = keep;

        int ow = _all.Count(r => r.Action == DbToDbOptions.ConflictDecision.Overwrite);
        int nv = _all.Count(r => r.Action == DbToDbOptions.ConflictDecision.NewValue);
        Summary = $"유지 {_all.Count - ow - nv} · 덮어쓰기 {ow} · 새 값 {nv}" +
                  "   |   저장한 결정은 다음 실행부터 반영됩니다.";
    }

    private void ShowDiffs()
    {
        Diffs.Clear();
        if (SelectedRow is not { } r) { DetailHead = "선택한 행의 달라지는 값"; return; }
        DetailHead = $"{r.SourceTable} #{r.SourcePk} → 타겟 #{r.TargetRecordId} — 달라지는 값 {r.Diffs.Count}개";
        foreach (var d in r.Diffs) Diffs.Add(d);
    }

    private void Bulk(object? selectedItems, string action)
    {
        var targets = selectedItems is IList { Count: > 0 } sel
            ? sel.Cast<ConflictRow>().ToList()
            : Rows.ToList();
        foreach (var r in targets) r.Action = action;
        Refresh();
    }

    private void Save()
    {
        // 기본값(유지)은 저장하지 않는다 — 파일에는 '사람이 정한 것' 만 남는다.
        var map = new Dictionary<string, DbToDbOptions.ConflictDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _all)
        {
            if (r.Action == DbToDbOptions.ConflictDecision.Keep) continue;

            Dictionary<string, string>? vals = null;
            if (r.Action == DbToDbOptions.ConflictDecision.NewValue)
            {
                vals = r.Diffs.Where(d => d.NewValue.Length > 0)
                              .ToDictionary(d => d.Column, d => d.NewValue, StringComparer.OrdinalIgnoreCase);
                if (vals.Count == 0)
                {
                    _dialogs.ShowWarning($"{r.SourceTable} #{r.SourcePk} 은 '새 값 입력' 인데 적어 넣은 값이 없습니다.\n" +
                                  "오른쪽 표에 값을 적거나 다른 결정으로 바꿔 주세요.", Title);
                    return;
                }
            }
            map[r.Key] = new DbToDbOptions.ConflictDecision(r.Action, vals);
        }

        try
        {
            ManualConflictStore.Save(ManualConflictStore.Overlay(ManualConflictStore.LoadForUpdate(), _all.Select(r => r.Key), map));
        }
        catch (Exception ex)
        {
            _dialogs.ShowError("저장 실패: " + ex.Message, Title);
            return;
        }

        Result = map;
        Close(true);
    }
}
