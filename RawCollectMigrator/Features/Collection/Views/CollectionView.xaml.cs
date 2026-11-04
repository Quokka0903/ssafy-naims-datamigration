using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.Collection.Services;
using RawCollectMigrator.Features.Collection.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.Collection.Views;

/// <summary>
/// 수집 원음 화면. 데이터 · 명령은 <see cref="CollectionViewModel"/> 이 갖고,
/// 여기에는 행 더블클릭으로 상세를 펼치는 화면 동작만 남긴다.
/// </summary>
public partial class CollectionView : UserControl
{
    public CollectionView()
    {
        InitializeComponent();
        ViewModel = new CollectionViewModel(new WpfDialogService(() => Window.GetWindow(this)));
        DataContext = ViewModel;
    }

    public CollectionViewModel ViewModel { get; }

    // ── 행 더블클릭 → 상세 확장/축소 ──
    // NOTE: RowDetailsVisibilityMode(Collapsed) 는 각 행의 DetailsVisibility 를 강제로 덮어쓰므로,
    //       Style Setter 바인딩 대신 로컬 값으로 직접 토글한다.
    //       또한 CheckBox 열의 편집 진입 로직에 MouseDoubleClick 이 흡수될 수 있어 Preview 로 잡는다.
    /// <summary>
    /// 행 더블클릭 시 상세 영역을 확장/축소한다. 체크박스 열 위 더블클릭은 체크 토글로 두고 확장은 무시한다.
    /// 처음 펼칠 때 한 번만 상세를 읽어 온다.
    /// </summary>
    private async void OnGridRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src) return;

        // 체크박스 컬럼 위에서의 더블클릭은 체크 토글로 취급하고 확장은 무시(원치 않는 확장 방지)
        if (FindAncestor<ToggleButton>(src) != null) return;

        var row = FindAncestor<DataGridRow>(src);
        if (row?.Item is not CollectionRow cr) return;

        cr.IsExpanded = !cr.IsExpanded;
        row.DetailsVisibility = cr.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;

        if (cr.IsExpanded && !cr.DetailLoaded)
        {
            cr.DetailLoaded = true;
            await CollectionDetailLoader.LoadAsync(cr);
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
