using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:파일부재해결] [NAIMS-ISSUE:MISSING-FILE-DECISION]
/// <summary>
/// 참조 파일이 없는 건들을 <b>리허설 단계에서 사람이 판단</b>하게 한다.
///
/// 왜 도구가 정하면 안 되나 — "파일이 없다" 의 뜻은 자료마다 다르다.
///   · 아직 안 받아온 파일   → 빈 값으로 싣고 나중에 채우는 게 맞다.
///   · 폐기된 자료           → 그 행은 버리는 게 맞다.
///   · 이름만 바뀐 파일       → 실제 파일을 지정해 주는 게 맞다.
/// 셋은 겉보기가 완전히 같아서 도구가 구별할 방법이 없다. 그런데 지금까지는 도구가
/// 말없이 첫 번째를 골라 왔다 — 그 결과가 "파일 부재 → 빈 값 적재 22건" 이라는
/// <b>통보</b>였다. 통보는 판단이 아니다.
///
/// 그래서 고아 레코드 해결과 같은 자리(리허설 결과 창)에 같은 방식으로 붙인다.
/// <b>기본은 '빈 값으로 적재'</b> — 아무것도 안 고르면 지금까지와 똑같이 동작한다.
///
/// 판단 단위가 <b>파일</b>인 이유 — 사람은 "이 파일이 없다" 로 판단하지 "PK 137번 행" 으로
/// 판단하지 않는다. 한 파일을 여러 행이 참조하면 결정도 함께 가는 것이 자연스럽다.
/// 어느 행이 걸려 있는지는 '참조한 레코드' 열에 그대로 보여 준다.
///
/// 결정은 config/manual_files.json 에 남아 재실행에도 이어진다(<see cref="ManualFileDecisionStore"/>).
/// </summary>
public sealed class MissingFileResolveViewModel : DialogViewModel
{
    private const string Title = "파일 부재 해결";
    private const string AllKinds = "전체";

    private readonly IDialogService _dialogs;
    private readonly List<MissingFileRow> _all = new();
    private string _selectedKind = AllKinds;
    private int _filterIndex;
    private string _summary = "";

    /// <param name="report">리허설 보고서(행별 참조 파일 부재 기록).</param>
    /// <param name="dialogs">메시지 · 파일 선택 창구.</param>
    public MissingFileResolveViewModel(MigrationReport report, IDialogService dialogs)
    {
        _dialogs = dialogs;
        CollectRows(report);
        RestoreSaved();

        _all.Sort((a, b) =>
        {
            int k = string.Compare(a.Kind, b.Kind, StringComparison.Ordinal);
            return k != 0 ? k : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
        });
        foreach (var r in _all) r.PropertyChanged += OnRowChanged;

        Kinds = new[] { AllKinds }
            .Concat(_all.Select(r => r.Kind).Distinct().OrderBy(x => x, StringComparer.Ordinal))
            .ToList();
        Header = $"참조 파일을 찾지 못한 파일 {_all.Count:N0}종 " +
                 $"(관련 레코드 {_all.Sum(r => r.Refs.Count):N0}건)";

        BulkEmptyCommand = new RelayCommand(p => Bulk(p, DbToDbOptions.MissingFileDecision.Empty));
        BulkDiscardCommand = new RelayCommand(p => Bulk(p, DbToDbOptions.MissingFileDecision.Discard));
        PickFileCommand = new RelayCommand(PickFile);
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => Close(false));
        Refresh();
    }

    public string Header { get; }
    public IReadOnlyList<string> Kinds { get; }
    /// <summary>보기에 걸린 행(종류 · 결정 필터 적용).</summary>
    public ObservableCollection<MissingFileRow> Rows { get; } = new();

    public string SelectedKind
    {
        get => _selectedKind;
        set { if (SetProperty(ref _selectedKind, value ?? AllKinds)) Refresh(); }
    }

    /// <summary>0 = 전체 · 1 = 빈 값만 · 2 = 정한 것만.</summary>
    public int FilterIndex
    {
        get => _filterIndex;
        set { if (SetProperty(ref _filterIndex, value)) Refresh(); }
    }

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    /// <summary>사용자가 저장한 결정(파일명 → 결정). 취소하면 null.</summary>
    public IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision>? Result { get; private set; }

    /// <summary>매개변수 = 표의 선택 행(IList). 선택이 없으면 보이는 행 전부.</summary>
    public ICommand BulkEmptyCommand { get; }
    public ICommand BulkDiscardCommand { get; }
    /// <summary>매개변수 = 대체 파일을 고를 행.</summary>
    public ICommand PickFileCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }

    private void CollectRows(MigrationReport report)
    {
        var byFile = new Dictionary<string, MissingFileRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in report.Tables)
            foreach (var (pk, kind, file) in t.MissingFileRefs)
            {
                if (string.IsNullOrWhiteSpace(file)) continue;
                if (!byFile.TryGetValue(file, out var row))
                {
                    row = new MissingFileRow { Kind = kind, FileName = file };
                    byFile[file] = row;
                    _all.Add(row);
                }
                if (!row.Refs.Any(r => r.Table == t.Source && r.Pk == pk))
                    row.Refs.Add((t.Source, pk));
            }
    }

    /// <summary>저장해 둔 결정을 되살린다.</summary>
    private void RestoreSaved()
    {
        var saved = ManualFileDecisionStore.Load();
        foreach (var r in _all)
            if (saved.TryGetValue(r.FileName, out var d))
            {
                r.Action = d.Action;
                r.SubstitutePath = d.SubstitutePath ?? "";
            }
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MissingFileRow.Action)) UpdateSummary();
    }

    private void Refresh()
    {
        string kind = SelectedKind == AllKinds ? "" : SelectedKind;
        Rows.Clear();
        foreach (var r in _all)
        {
            if (kind.Length > 0 && r.Kind != kind) continue;
            bool decided = r.Action != DbToDbOptions.MissingFileDecision.Empty;
            if (FilterIndex == 1 && decided) continue;
            if (FilterIndex == 2 && !decided) continue;
            Rows.Add(r);
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        int discard = _all.Count(r => r.Action == DbToDbOptions.MissingFileDecision.Discard);
        int sub = _all.Count(r => r.Action == DbToDbOptions.MissingFileDecision.Substitute);
        int empty = _all.Count - discard - sub;
        int discardRows = _all.Where(r => r.Action == DbToDbOptions.MissingFileDecision.Discard)
                              .Sum(r => r.Refs.Count);
        Summary = $"빈 값 {empty}종 · 버림 {discard}종(레코드 {discardRows}건) · 대체 지정 {sub}종" +
                  "   |   저장한 결정은 다음 리허설부터 반영됩니다.";
    }

    private void Bulk(object? selectedItems, string action)
    {
        var targets = selectedItems is IList { Count: > 0 } sel
            ? sel.Cast<MissingFileRow>().ToList()
            : Rows.ToList();
        foreach (var r in targets) r.Action = action;
        Refresh();
    }

    /// <summary>대체 파일을 고른다. 고르면 결정도 '다른 파일 지정' 으로 함께 바뀐다.</summary>
    private void PickFile(object? parameter)
    {
        if (parameter is not MissingFileRow row) return;
        var path = _dialogs.PickOpenFile($"'{row.FileName}' 대신 쓸 파일 선택", "모든 파일 (*.*)|*.*");
        if (path == null) return;

        row.SubstitutePath = path;
        row.Action = DbToDbOptions.MissingFileDecision.Substitute;
        Refresh();
    }

    private void Save()
    {
        // '다른 파일 지정' 인데 경로가 비어 있으면 아무 일도 안 하는 결정이 된다 — 미리 막는다.
        var bad = _all.FirstOrDefault(r =>
            r.Action == DbToDbOptions.MissingFileDecision.Substitute
            && string.IsNullOrWhiteSpace(r.SubstitutePath));
        if (bad != null)
        {
            _dialogs.ShowWarning($"'{bad.FileName}' 은 '다른 파일 지정' 인데 파일을 고르지 않았습니다.\n" +
                          "[찾기…] 로 파일을 고르거나 다른 결정으로 바꿔 주세요.", Title);
            return;
        }

        // 기본값(빈 값 적재)은 저장하지 않는다 — 파일에는 '사람이 정한 것' 만 남는다.
        var map = new Dictionary<string, DbToDbOptions.MissingFileDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in _all)
        {
            if (r.Action == DbToDbOptions.MissingFileDecision.Empty) continue;
            map[r.FileName] = new DbToDbOptions.MissingFileDecision(
                r.Action,
                r.Action == DbToDbOptions.MissingFileDecision.Substitute ? r.SubstitutePath : null);
        }

        try
        {
            ManualFileDecisionStore.Save(ManualFileDecisionStore.Overlay(ManualFileDecisionStore.LoadForUpdate(), _all.Select(r => r.FileName), map));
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
