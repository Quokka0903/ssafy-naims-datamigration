using System.Collections.ObjectModel;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:DB선택]
/// <summary>
/// 고른 서버 안의 DB 를 판정과 함께 나열하고, 타겟으로 쓸 DB 하나를 고르게 한다.
/// 시스템 DB·NAIMS2 아님·세대 섞임은 목록에는 보이되 고를 수 없다(<see cref="TargetDatabaseInfo.CanUseAsTarget"/>).
/// </summary>
public sealed class TargetDatabasePickerViewModel : DialogViewModel
{
    private readonly string _serverConnStr;
    private TargetDatabaseInfo? _selected;
    private string _status = "DB 목록을 읽는 중…";

    /// <param name="serverConnStr">서버 접속문자열(Database 는 무시한다).</param>
    /// <param name="serverLabel">창 머리에 보일 서버 표기.</param>
    public TargetDatabasePickerViewModel(string serverConnStr, string serverLabel)
    {
        _serverConnStr = serverConnStr;
        Header = $"타겟 DB 선택 — {serverLabel}";
        LoadCommand = new AsyncRelayCommand(LoadAsync);
        OkCommand = new RelayCommand(Ok, () => Selected?.CanUseAsTarget == true);
        CancelCommand = new RelayCommand(() => Close(false));
    }

    public string Header { get; }
    public ObservableCollection<TargetDatabaseInfo> Rows { get; } = new();
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public TargetDatabaseInfo? Selected
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>고른 DB 이름. 취소하면 null.</summary>
    public string? PickedDatabase { get; private set; }

    public AsyncRelayCommand LoadCommand { get; }
    public ICommand OkCommand { get; }
    public ICommand CancelCommand { get; }

    private async Task LoadAsync()
    {
        try
        {
            var list = await TargetDatabaseCatalog.ListAsync(_serverConnStr);
            Rows.Clear();
            // 고를 수 있는 DB 를 위로 — 그다음 이름순.
            foreach (var d in list.OrderByDescending(x => x.CanUseAsTarget).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                Rows.Add(d);
            int usable = list.Count(x => x.CanUseAsTarget);
            int unreadable = list.Count(x => x.Kind == TargetDatabaseKind.Unreadable);
            Status = $"DB {list.Count}개 · 타겟으로 쓸 수 있는 NAIMS2 DB {usable}개. " +
                     "회색 행(시스템 DB · NAIMS2 아님 · 세대 섞임 · 읽지 못함)은 고를 수 없습니다." +
                     (unreadable > 0 ? $" 읽지 못한 DB {unreadable}개 — 판정 문구의 사유를 확인하세요." : "");
            Selected = Rows.FirstOrDefault(x => x.CanUseAsTarget);
        }
        catch (Exception ex)
        {
            Status = "DB 목록을 읽지 못했습니다 — " + ex.Message;
        }
    }

    private void Ok()
    {
        if (Selected is not { CanUseAsTarget: true } d) return;
        PickedDatabase = d.Name;
        Close(true);
    }
}
