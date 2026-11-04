using System.Windows.Input;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// 비동기 명령. 실행 중에는 다시 누를 수 없다(중복 실행 방지).
/// 예외 처리는 명령 본문(ViewModel)의 몫이다 — 여기서 삼키지 않는다.
/// </summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private bool _running;

    /// <param name="execute">실행 본문(명령 매개변수를 받는다).</param>
    /// <param name="canExecute">실행 가능 여부. null 이면 실행 중이 아닐 때 늘 가능.</param>
    public AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    /// <param name="execute">실행 본문(매개변수 없음).</param>
    /// <param name="canExecute">실행 가능 여부. null 이면 실행 중이 아닐 때 늘 가능.</param>
    public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute())
    {
    }

    /// <summary>지금 실행 중인지.</summary>
    public bool IsRunning => _running;

    /// <inheritdoc />
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    /// <inheritdoc />
    public bool CanExecute(object? parameter) => !_running && (_canExecute?.Invoke(parameter) ?? true);

    /// <inheritdoc />
    public async void Execute(object? parameter) => await ExecuteAsync(parameter);

    /// <summary>실행하고 끝날 때까지 기다린다(시험 · 다른 명령에서 이어 부를 때).</summary>
    public async Task ExecuteAsync(object? parameter = null)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            await _execute(parameter);
        }
        finally
        {
            _running = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
