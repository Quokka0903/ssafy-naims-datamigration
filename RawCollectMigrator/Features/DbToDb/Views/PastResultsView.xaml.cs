using System.Windows;
using System.Windows.Controls;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:지난결과탭]
/// <summary>최상단 「지난 이관 결과」 탭. 화면 로직은 <see cref="PastResultsViewModel"/> 에 있다.</summary>
public partial class PastResultsView : UserControl
{
    public PastResultsView()
    {
        InitializeComponent();
        // 이 탭이 보일 때마다 목록을 다시 읽는다 — 방금 끝난 세션도 바로 보이게.
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) ViewModel?.Refresh(); };
    }

    public PastResultsViewModel? ViewModel { get; private set; }

    /// <summary>
    /// 결과 창을 여는 쪽(DB→DB 화면)을 잇는다. 결과 대조는 그 화면의 지금 접속으로 해야 하므로
    /// 여는 일 자체는 그쪽에 맡긴다(MainWindow 가 부른다).
    /// </summary>
    public void Attach(Action<string> openResult)
    {
        ViewModel = new PastResultsViewModel(openResult, new WpfDialogService(() => Window.GetWindow(this)));
        DataContext = ViewModel;
        if (IsVisible) ViewModel.Refresh();
    }
}
