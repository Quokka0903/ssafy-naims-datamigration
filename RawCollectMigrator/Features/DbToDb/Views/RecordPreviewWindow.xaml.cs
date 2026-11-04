using System.Windows;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:미리보기]
/// <summary>레코드 미리보기 창. 화면 로직은 <see cref="RecordPreviewViewModel"/> 에 있다.</summary>
public partial class RecordPreviewWindow : Window
{
    public RecordPreviewWindow(DbToDbOptions opt, string sourceTable, long sourcePk,
                               string targetTable, long targetRecordId)
    {
        InitializeComponent();
        var vm = new RecordPreviewViewModel(opt, sourceTable, sourcePk, targetTable, targetRecordId);
        DialogViewModel.Attach(this, vm);
        Loaded += async (_, _) => await vm.LoadAsync();
    }
}
