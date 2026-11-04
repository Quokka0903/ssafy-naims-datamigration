using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>충돌 행 안의 달라지는 컬럼 하나(타겟 값 · 소스 값 · 사람이 적은 새 값).</summary>
public sealed class ConflictDiffRow : ObservableObject
{
    private string _newValue = "";

    public string Column { get; init; } = "";
    public string TargetValue { get; init; } = "";
    public string SourceValue { get; init; } = "";

    public string NewValue
    {
        get => _newValue;
        set
        {
            _newValue = value ?? "";
            OnPropertyChanged();
            Changed?.Invoke();
        }
    }

    /// <summary>새 값이 바뀌면 부르는 콜백(행의 결정을 '새 값 입력' 으로 맞추는 데 쓴다).</summary>
    internal Action? Changed { get; set; }
}
