using System.Windows.Input;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// 동기 명령. 버튼 · 메뉴의 Command 에 묶는다.
/// 실행 가능 여부는 WPF 가 입력 이벤트마다 다시 묻는다(<see cref="CommandManager.RequerySuggested"/>).
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    /// <param name="execute">실행 본문(명령 매개변수를 받는다).</param>
    /// <param name="canExecute">실행 가능 여부. null 이면 늘 가능.</param>
    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    /// <param name="execute">실행 본문(매개변수 없음).</param>
    /// <param name="canExecute">실행 가능 여부. null 이면 늘 가능.</param>
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute())
    {
    }

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <inheritdoc />
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;

    /// <inheritdoc />
    public void Execute(object? parameter) => _execute(parameter);
}
