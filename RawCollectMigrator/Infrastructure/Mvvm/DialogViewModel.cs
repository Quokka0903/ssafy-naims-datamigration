using System.Windows;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// 대화상자 ViewModel 의 바탕. 닫기는 <see cref="CloseRequested"/> 로 창에 요청한다
/// (ViewModel 이 창을 직접 닫지 않는다). 창 쪽은 <see cref="Attach"/> 한 줄로 연결한다.
/// </summary>
public abstract class DialogViewModel : ObservableObject
{
    /// <summary>창을 닫아 달라는 요청. 인자는 DialogResult(취소 = false, 확인 = true).</summary>
    public event EventHandler<bool?>? CloseRequested;

    /// <summary>창에 닫기를 요청한다.</summary>
    protected void Close(bool? dialogResult) => CloseRequested?.Invoke(this, dialogResult);

    /// <summary>창의 DataContext 를 이 ViewModel 로 두고, 닫기 요청을 DialogResult 로 잇는다.</summary>
    public static void Attach(Window window, DialogViewModel vm)
    {
        window.DataContext = vm;
        vm.CloseRequested += (_, result) =>
        {
            // ShowDialog 로 띄운 창만 DialogResult 를 받을 수 있다. Show 로 띄웠으면 그냥 닫는다.
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = result;
            else window.Close();
        };
    }
}
