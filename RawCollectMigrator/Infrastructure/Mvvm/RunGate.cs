using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// 한 화면 안의 여러 실행(점검 · 이관 · 복구 …)이 동시에 돌지 않게 하는 관문.
/// 한 번에 하나만 <see cref="Begin"/> 할 수 있고, 그 동안 <see cref="Stop"/> 으로 취소를 요청할 수 있다.
/// 상태가 바뀌면 명령들의 실행 가능 여부를 다시 묻게 한다.
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "취소 토큰은 Begin 에서 만들고 End 에서 정리한다(실행 사이에는 null).")]
public sealed class RunGate
{
    private CancellationTokenSource? _cts;

    /// <summary>실행이 시작되거나 끝났을 때.</summary>
    public event EventHandler? Changed;

    /// <summary>무언가 실행 중인지.</summary>
    public bool IsBusy => _cts != null;

    /// <summary>실행을 시작한다. 이미 실행 중이면 null(무시).</summary>
    public CancellationTokenSource? Begin()
    {
        if (_cts != null) return null;
        _cts = new CancellationTokenSource();
        Raise();
        return _cts;
    }

    /// <summary>실행을 끝낸다. 먼저 비워 취소 요청이 폐기된 토큰을 건드리지 않게 한다.</summary>
    public void End()
    {
        var cts = _cts;
        _cts = null;
        cts?.Dispose();
        Raise();
    }

    /// <summary>진행 중인 실행에 취소를 요청한다. 실행 중이 아니면 무시된다.</summary>
    public void Stop()
    {
        try { _cts?.Cancel(); }
        catch (ObjectDisposedException) { /* 이미 끝난 실행 — 무시 */ }
    }

    private void Raise()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        CommandManager.InvalidateRequerySuggested();
    }
}
