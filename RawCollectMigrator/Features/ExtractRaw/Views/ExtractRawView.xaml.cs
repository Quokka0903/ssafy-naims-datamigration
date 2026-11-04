using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Features.ExtractRaw.Services;
using RawCollectMigrator.Features.ExtractRaw.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.ExtractRaw.Views;

/// <summary>
/// 발췌 원음 화면. 데이터 · 명령은 <see cref="ExtractRawViewModel"/> 이 갖고,
/// 여기에는 행 더블클릭으로 상세를 펼치는 화면 동작만 남긴다.
/// </summary>
public partial class ExtractRawView : UserControl
{
    /// <summary>CP949(EUC-KR) 등 레거시 코드페이지를 쓰려면 인코딩 공급자를 먼저 등록해야 하므로 정적 생성자에서 1회 등록한다.</summary>
    static ExtractRawView()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ExtractRawView()
    {
        InitializeComponent();
        ViewModel = new ExtractRawViewModel(new WpfDialogService(() => Window.GetWindow(this)));
        DataContext = ViewModel;
        Loaded += (_, _) => ViewModel.SyncPathsFromSession();
    }

    public ExtractRawViewModel ViewModel { get; }

    /// <summary>작업 화면 진입 직후 자동 스캔(MainWindow 가 부른다).</summary>
    public Task AutoScanAsync() => ViewModel.AutoScanAsync();

    // ── 행 더블클릭 → 상세 확장/축소 ──
    private async void OnRowDoubleClick(object sender, MouseButtonEventArgs e) => await ToggleRowAsync(e);

    /// <summary>더블클릭한 행을 펼치거나 접고, 처음 펼칠 때만 상세를 읽어 온다.</summary>
    private static async Task ToggleRowAsync(MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src) return;
        var row = FindAncestor<DataGridRow>(src);
        if (row?.Item is not ExtractItem it) return;

        it.IsExpanded = !it.IsExpanded;
        row.DetailsVisibility = it.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;

        if (it.IsExpanded && !it.DetailLoaded)
        {
            it.DetailLoaded = true;
            await ExtractDetailLoader.LoadAsync(it);
        }
    }

    /// <summary>비주얼 트리를 거슬러 올라가며 T 타입 조상을 찾는다.</summary>
    private static T? FindAncestor<T>(DependencyObject start) where T : DependencyObject
    {
        for (var d = start; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }
}
