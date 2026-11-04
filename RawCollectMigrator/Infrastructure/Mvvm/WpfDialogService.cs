using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace RawCollectMigrator.Infrastructure.Mvvm;

/// <summary><see cref="IDialogService"/> 의 WPF 구현(MessageBox · 파일/폴더 대화상자).</summary>
public sealed class WpfDialogService : IDialogService
{
    private readonly Func<Window?> _owner;

    /// <param name="owner">대화상자의 주인 창을 돌려주는 함수(없으면 주인 없이 띄운다).</param>
    public WpfDialogService(Func<Window?>? owner = null) => _owner = owner ?? (() => null);

    /// <summary>주인 창 없이 쓰는 공용 인스턴스.</summary>
    public static WpfDialogService Default { get; } = new();

    /// <inheritdoc />
    public void ShowInfo(string message, string title) => Show(message, title, MessageBoxImage.Information);

    /// <inheritdoc />
    public void ShowWarning(string message, string title) => Show(message, title, MessageBoxImage.Warning);

    /// <inheritdoc />
    public void ShowError(string message, string title) => Show(message, title, MessageBoxImage.Error);

    /// <inheritdoc />
    public bool Confirm(string message, string title, bool warning = false)
    {
        var icon = warning ? MessageBoxImage.Warning : MessageBoxImage.Question;
        var owner = _owner();
        var r = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, icon)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, icon);
        return r == MessageBoxResult.Yes;
    }

    /// <inheritdoc />
    public bool ConfirmOkCancel(string message, string title, bool warning = true)
    {
        var icon = warning ? MessageBoxImage.Warning : MessageBoxImage.Question;
        var owner = _owner();
        var r = owner != null
            ? MessageBox.Show(owner, message, title, MessageBoxButton.OKCancel, icon)
            : MessageBox.Show(message, title, MessageBoxButton.OKCancel, icon);
        return r == MessageBoxResult.OK;
    }

    /// <inheritdoc />
    public void OpenFolder(string path, string title)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowWarning("폴더를 열 수 없습니다: " + ex.Message, title); }
    }

    /// <inheritdoc />
    public string? PickFolder(string title, string? initialDirectory = null)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dlg.InitialDirectory = initialDirectory;
        return dlg.ShowDialog(_owner()) == true ? dlg.FolderName : null;
    }

    /// <inheritdoc />
    public string? PickOpenFile(string title, string filter, string? initialDirectory = null, string? fileName = null)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, FileName = fileName ?? "" };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dlg.InitialDirectory = initialDirectory;
        return dlg.ShowDialog(_owner()) == true ? dlg.FileName : null;
    }

    /// <inheritdoc />
    public string? PickSaveFile(string title, string filter, string defaultFileName, string? initialDirectory = null)
    {
        var dlg = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultFileName };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dlg.InitialDirectory = initialDirectory;
        return dlg.ShowDialog(_owner()) == true ? dlg.FileName : null;
    }

    private void Show(string message, string title, MessageBoxImage icon)
    {
        var owner = _owner();
        if (owner != null) MessageBox.Show(owner, message, title, MessageBoxButton.OK, icon);
        else MessageBox.Show(message, title, MessageBoxButton.OK, icon);
    }
}
