using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:미리보기]
/// <summary>
/// 레코드 한 건의 바이너리 자료(원음 · 그램 · 영상)를 소스 원본 파일과 타겟 blob 으로 나란히 보여 준다.
/// 왼쪽 · 오른쪽이 같은 그림이어야 정상이다.
/// </summary>
public sealed class RecordPreviewViewModel : DialogViewModel
{
    private readonly DbToDbOptions _opt;
    private readonly string _sourceTable, _targetTable;
    private readonly long _sourcePk, _targetId;
    private string _sourceTitle = "소스 (레거시 파싱)";
    private string _targetTitle = "타겟 (R8 66B 파싱)";
    private string _status = "";

    public RecordPreviewViewModel(DbToDbOptions opt, string sourceTable, long sourcePk,
                                  string targetTable, long targetRecordId)
    {
        _opt = opt;
        _sourceTable = sourceTable; _sourcePk = sourcePk;
        _targetTable = targetTable; _targetId = targetRecordId;
        Header = $"{sourceTable} #{sourcePk}  →  {targetTable} #{(targetRecordId > 0 ? targetRecordId.ToString() : "(미상)")}";
        CloseCommand = new RelayCommand(() => Close(null));
    }

    public string Header { get; }
    public ObservableCollection<RecordPreviewBuilder.PanelItem> SourcePanels { get; } = new();
    public ObservableCollection<RecordPreviewBuilder.PanelItem> TargetPanels { get; } = new();
    public string SourceTitle { get => _sourceTitle; private set => SetProperty(ref _sourceTitle, value); }
    public string TargetTitle { get => _targetTitle; private set => SetProperty(ref _targetTitle, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public ICommand CloseCommand { get; }

    /// <summary>양쪽 패널을 읽는다(창이 뜬 뒤 한 번).</summary>
    public async Task LoadAsync()
    {
        Status = "읽는 중…";
        try
        {
            var res = await RecordPreviewBuilder.BuildAsync(
                _opt, _sourceTable, _sourcePk, _targetTable, _targetId);

            SourcePanels.Clear(); TargetPanels.Clear();
            foreach (var p in res.Source) SourcePanels.Add(p);
            foreach (var p in res.Target) TargetPanels.Add(p);

            SourceTitle = res.SourceTitle;
            TargetTitle = res.TargetTitle;
            Status = res.Note;
        }
        catch (Exception ex)
        {
            Status = "로드 실패: " + ex.Message;
        }
    }
}
