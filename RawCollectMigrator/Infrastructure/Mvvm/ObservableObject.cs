using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// ViewModel · 바인딩 모델의 공통 바탕. 속성 값이 바뀌면 <see cref="PropertyChanged"/> 를 알린다.
/// 외부 MVVM 패키지 없이 쓰려고 저장소 안에 둔 최소 구현이다(오프라인 유지보수 — 패키지 복원이 필요 없다).
/// </summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>값이 다를 때만 필드를 바꾸고 알린다.</summary>
    /// <returns>바뀌었으면 true.</returns>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>속성이 바뀌었음을 알린다(계산 속성 갱신에도 쓴다).</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
