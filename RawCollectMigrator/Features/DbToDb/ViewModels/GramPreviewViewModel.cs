using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>
/// 레거시 .grm 미리보기(진단용). 실제 마이그레이션 전에 GramConverter / LegacyGrmReader / GramHeader66
/// 파싱과 R8 변환이 올바른지 눈으로 확인하는 용도이며, 원본 파일을 수정하지 않는다.
/// </summary>
public sealed class GramPreviewViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private string _path = "";

    public GramPreviewViewModel(IDialogService dialogs)
    {
        _dialogs = dialogs;
        BrowseCommand = new RelayCommand(Browse);
        InspectCommand = new RelayCommand(Inspect);
    }

    public string Path { get => _path; set => SetProperty(ref _path, value ?? ""); }
    public ObservableCollection<InspectionLine> Lines { get; } = new();
    public ICommand BrowseCommand { get; }
    public ICommand InspectCommand { get; }

    /// <summary>.grm 파일을 고른다(취소 시 그대로).</summary>
    private void Browse()
    {
        var picked = _dialogs.PickOpenFile(".grm 파일 선택", "gram files (*.grm)|*.grm|All files (*.*)|*.*");
        if (picked != null) Path = picked;
    }

    /// <summary>경로의 .grm 을 분석해 결과 줄을 다시 채운다.</summary>
    private void Inspect()
    {
        Lines.Clear();
        foreach (var line in GramInspectionReport.Build(Path.Trim())) Lines.Add(line);
    }
}
