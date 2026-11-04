using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>고아 레코드 해결 대상 행 하나(부모를 못 찾은 FK 하나).</summary>
public sealed class OrphanRow : ObservableObject
{
    private ParentChoice? _chosen;

    public string SourceTable { get; init; } = "";
    public string TargetTable { get; init; } = "";
    public long SourcePk { get; init; }
    public string FkColumn { get; init; } = "";
    public string ParentTable { get; init; } = "";
    public long RawFk { get; init; }
    public string Reason { get; init; } = "";
    /// <summary>소스 행 몇 컬럼 요약(무엇을 버리는지 알고 정하도록).</summary>
    public string Preview { get; set; } = "";
    public IReadOnlyList<ParentChoice> Candidates { get; init; } = Array.Empty<ParentChoice>();

    public ParentChoice? Chosen
    {
        get => _chosen;
        set
        {
            _chosen = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDiscarded));
        }
    }

    public bool IsDiscarded => (Chosen?.RecordId ?? 0) == 0;

    /// <summary>결정 저장 키(소스표 · 소스 PK · FK 컬럼).</summary>
    public string Key => DbToDbOptions.ManualFkKey(SourceTable, SourcePk, FkColumn);
}
