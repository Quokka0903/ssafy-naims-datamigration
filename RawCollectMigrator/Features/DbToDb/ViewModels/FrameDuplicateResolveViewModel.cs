using System.Collections;
using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

public sealed class FrameDuplicateResolveViewModel : DialogViewModel
{
    private readonly IReadOnlyList<FrameDuplicateCandidate> _candidates;
    private readonly IReadOnlyDictionary<string, FrameDuplicateDecision> _saved;
    private readonly Action<IReadOnlyDictionary<string, FrameDuplicateDecision>> _save;
    private readonly IDialogService _dialogs;
    private FrameDuplicateRow? _selected;
    private string _summary = "";

    public FrameDuplicateResolveViewModel(IReadOnlyList<FrameDuplicateCandidate> candidates,
        IReadOnlyDictionary<string, FrameDuplicateDecision> saved,
        Action<IReadOnlyDictionary<string, FrameDuplicateDecision>> save, IDialogService dialogs)
    {
        _candidates = candidates; _saved = saved; _save = save; _dialogs = dialogs;
        int groupNumber = 0;
        foreach (var group in candidates.GroupBy(c => c.GroupKey))
        {
            groupNumber++;
            foreach (var candidate in group.OrderBy(c => c.SourcePk))
            {
                var row = new FrameDuplicateRow
                {
                    Candidate = candidate, GroupNumber = groupNumber,
                    Roots = group.Where(c => c.SourcePk != candidate.SourcePk).OrderBy(c => c.SourcePk)
                        .Select(c => new FrameRootChoice(c.SourcePk, $"{c.SourcePk} · {c.ChangedAt:yyyy-MM-dd HH:mm:ss}")).ToArray(),
                };
                if (FrameDuplicateReview.DecisionFor(candidate, candidates, saved) is { } decision)
                { row.Action = decision.Action; row.CanonicalSourcePk = decision.CanonicalSourcePk; }
                Rows.Add(row);
                row.PropertyChanged += (_, _) => RefreshSummary();
            }
        }
        Header = $"동일 특징값 후보 {groupNumber:N0}그룹 · {Rows.Count:N0}행";
        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => Close(false));
        SeparateSelectedCommand = new RelayCommand(p => SetSelected(p, FrameDuplicateDecision.Separate));
        PendingSelectedCommand = new RelayCommand(p => SetSelected(p, ""));
        SelectedRow = Rows.FirstOrDefault();
        RefreshSummary();
    }

    public string Header { get; }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public ObservableCollection<FrameDuplicateRow> Rows { get; } = new();
    public ObservableCollection<KeyValuePair<string,string>> Features { get; } = new();
    public FrameDuplicateRow? SelectedRow
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            Features.Clear();
            if (value != null)
                for (int i=0; i<value.Candidate.Features.Count; i++)
                    Features.Add(new($"MFB_VALUE_{i+1}", value.Candidate.Features[i]?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "NULL"));
        }
    }
    public IReadOnlyDictionary<string, FrameDuplicateDecision>? Result { get; private set; }
    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand SeparateSelectedCommand { get; }
    public ICommand PendingSelectedCommand { get; }

    private Dictionary<string, FrameDuplicateDecision> Current() => Rows.Where(r => r.Action.Length > 0)
        .ToDictionary(r => r.Candidate.Key, r => new FrameDuplicateDecision(r.Action, r.Candidate.Fingerprint, r.CanonicalSourcePk));
    private void RefreshSummary()
    {
        var decisions = Current();
        int pending = _candidates.Count(c => FrameDuplicateReview.DecisionFor(c, _candidates, decisions) == null);
        Summary = $"미결 {pending:N0}행 · 미결 후보는 실제 이관 전에 다시 확인해야 합니다.";
    }
    private static void SetSelected(object? parameter, string action)
    {
        if (parameter is not IList selected) return;
        foreach (var row in selected.Cast<object>().OfType<FrameDuplicateRow>().ToArray()) row.Action = action;
    }
    private void Save()
    {
        var current = Current();
        var invalid = Rows.FirstOrDefault(r => r.Action.Length > 0 && FrameDuplicateReview.DecisionFor(r.Candidate, _candidates, current) == null);
        if (invalid != null)
        {
            _dialogs.ShowWarning($"FRAME_ID {invalid.SourcePk}: 대표 원본을 같은 그룹에서 고르고 그 원본을 '별개 행으로 수용'으로 지정하세요.", "프레임 중복 판정");
            return;
        }
        var merged = new Dictionary<string, FrameDuplicateDecision>(_saved, StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in _candidates) merged.Remove(candidate.Key);
        foreach (var pair in current) merged[pair.Key] = pair.Value;
        try { _save(merged); }
        catch (Exception ex) { _dialogs.ShowError("선택을 저장하지 못했습니다: " + ex.Message, "프레임 중복 판정"); return; }
        Result = merged;
        Close(true);
    }
}
