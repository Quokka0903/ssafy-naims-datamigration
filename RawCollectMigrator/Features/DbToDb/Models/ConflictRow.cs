using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>멱등 충돌 해결 대상 행 하나(타겟에 이미 있고 값이 다른 행).</summary>
public sealed class ConflictRow : ObservableObject
{
    private string _action = DbToDbOptions.ConflictDecision.Keep;

    public string SourceTable { get; init; } = "";
    public long SourcePk { get; init; }
    public long TargetRecordId { get; init; }
    public List<ConflictDiffRow> Diffs { get; } = new();

    public string DiffSummary => Diffs.Count == 0 ? ""
        : Diffs.Count <= 3
            ? string.Join(", ", Diffs.Select(d => d.Column))
            : $"{Diffs[0].Column} 외 {Diffs.Count - 1}개";

    public IReadOnlyList<ConflictChoice> Choices => ConflictChoice.All;

    public string Action
    {
        get => _action;
        set
        {
            if (_action == value) return;
            _action = value;
            // '새 값' 을 풀면 적어 둔 값도 지운다 — 안 쓰는 값이 남으면 무엇이 유효한지 알 수 없다.
            if (value != DbToDbOptions.ConflictDecision.NewValue)
                foreach (var d in Diffs) d.NewValue = "";
            OnPropertyChanged();
        }
    }

    /// <summary>결정 저장 키(소스표 · 소스 PK).</summary>
    public string Key => DbToDbOptions.ConflictKey(SourceTable, SourcePk);
}
