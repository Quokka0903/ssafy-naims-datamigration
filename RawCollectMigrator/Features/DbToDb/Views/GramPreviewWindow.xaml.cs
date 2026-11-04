using System.Windows;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

/// <summary>
/// 레거시 .grm 미리보기 창(진단용, 읽기 전용). 화면 로직은 <see cref="GramPreviewViewModel"/>,
/// 분석은 <see cref="GramInspectionReport"/> 에 있다.
/// </summary>
public partial class GramPreviewWindow : Window
{
    /// <param name="initialPath">미리 채울 .grm 경로(없으면 빈 칸).</param>
    public GramPreviewWindow(string? initialPath = null)
    {
        InitializeComponent();
        DataContext = new GramPreviewViewModel(new WpfDialogService(() => this)) { Path = initialPath ?? "" };
    }
}
