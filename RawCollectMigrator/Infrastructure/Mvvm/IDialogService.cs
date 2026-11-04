namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary>
/// ViewModel 이 사용자에게 묻거나 알릴 때 쓰는 창구. ViewModel 은 WPF 창을 직접 띄우지 않는다
/// (그래야 화면 없이 시험할 수 있고, 화면 문구 · 모양을 바꿀 때 로직을 건드리지 않는다).
/// </summary>
public interface IDialogService
{
    /// <summary>안내.</summary>
    void ShowInfo(string message, string title);

    /// <summary>경고.</summary>
    void ShowWarning(string message, string title);

    /// <summary>오류.</summary>
    void ShowError(string message, string title);

    /// <summary>예/아니오. 예면 true.</summary>
    bool Confirm(string message, string title, bool warning = false);

    /// <summary>확인/취소(경고 아이콘). 확인이면 true — 되돌리기 어려운 작업 직전에 쓴다.</summary>
    bool ConfirmOkCancel(string message, string title, bool warning = true);

    /// <summary>탐색기로 폴더를 연다. 실패하면 경고를 띄운다.</summary>
    void OpenFolder(string path, string title);

    /// <summary>폴더 고르기. 취소면 null.</summary>
    string? PickFolder(string title, string? initialDirectory = null);

    /// <summary>열 파일 고르기. 취소면 null.</summary>
    string? PickOpenFile(string title, string filter, string? initialDirectory = null, string? fileName = null);

    /// <summary>저장할 파일 고르기. 취소면 null.</summary>
    string? PickSaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null);
}
