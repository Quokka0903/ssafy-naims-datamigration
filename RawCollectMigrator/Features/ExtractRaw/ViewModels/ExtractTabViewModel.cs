using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.ExtractRaw.ViewModels;

/// <summary>
/// 발췌 원음 화면의 탭 하나(협대역 또는 단주기): 루트 경로, 스캔 결과, 빈 폴더 필터, 요약, 전체 선택/해제.
/// 두 탭은 스캔 함수와 요약 문구만 다르다.
/// </summary>
public sealed class ExtractTabViewModel : ObservableObject
{
    /// <summary>폴더 고르기 창의 기본 시작 위치(경로가 아직 없을 때).</summary>
    private const string DefaultPickRoot = @"\192.168.111.165\naims_share\MSU";

    private readonly IDialogService _dialogs;
    private readonly string _folderTitle;
    private readonly string _scanningText;
    private readonly string _errorTitle;
    private readonly Func<string, List<ExtractItem>> _scan;
    private readonly Func<ExtractTabViewModel, string> _summarize;
    private readonly Action<string> _storeRoot;
    private readonly Action _selectionChanged;
    private string _path = "";
    private bool _includeEmpty;
    private string _summary = "대기";

    /// <param name="dialogs">메시지 창구.</param>
    /// <param name="folderTitle">폴더 고르기 창 제목.</param>
    /// <param name="scanningText">스캔 중 요약 문구.</param>
    /// <param name="errorTitle">스캔 오류 창 제목.</param>
    /// <param name="scan">루트 경로를 받아 항목을 찾는 함수(백그라운드에서 부른다).</param>
    /// <param name="summarize">요약 문구를 만드는 함수.</param>
    /// <param name="storeRoot">스캔한 경로를 접속·경로 단일 원본(AppSession)에 반영하는 함수.</param>
    /// <param name="selectionChanged">항목 선택이 바뀌면 부를 함수.</param>
    public ExtractTabViewModel(
        IDialogService dialogs, string folderTitle, string scanningText, string errorTitle,
        Func<string, List<ExtractItem>> scan, Func<ExtractTabViewModel, string> summarize,
        Action<string> storeRoot, Action selectionChanged)
    {
        _dialogs = dialogs;
        _folderTitle = folderTitle;
        _scanningText = scanningText;
        _errorTitle = errorTitle;
        _scan = scan;
        _summarize = summarize;
        _storeRoot = storeRoot;
        _selectionChanged = selectionChanged;

        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is ExtractItem it && IsVisible(it);

        PickFolderCommand = new RelayCommand(PickFolder);
        ScanCommand = new AsyncRelayCommand(ScanAsync);
        SelectAllCommand = new RelayCommand(() => SetSelection(true));
        SelectNoneCommand = new RelayCommand(() => SetSelection(false));
    }

    /// <summary>스캔 결과 원본.</summary>
    public ObservableCollection<ExtractItem> Items { get; } = new();

    /// <summary>빈 폴더 필터를 건 표시용 뷰(그리드가 바인딩한다).</summary>
    public ICollectionView View { get; }

    public ICommand PickFolderCommand { get; }
    public AsyncRelayCommand ScanCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }

    /// <summary>스캔할 루트 경로.</summary>
    public string Path { get => _path; set => SetProperty(ref _path, value); }

    /// <summary>요약 문구.</summary>
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    /// <summary>WAV 없는 폴더도 보일지. 기본은 숨김.</summary>
    public bool IncludeEmpty
    {
        get => _includeEmpty;
        set
        {
            if (!SetProperty(ref _includeEmpty, value)) return;
            View.Refresh();
            RefreshSummary();
        }
    }

    /// <summary>화면에 보이는 항목인지 — WAV 가 있거나 빈 폴더 포함이 켜졌을 때.</summary>
    public bool IsVisible(ExtractItem it) => IncludeEmpty || it.WavCount > 0;

    /// <summary>선택 갱신을 잠시 멈춘다(전체 선택처럼 한꺼번에 바꿀 때 매 항목마다 다시 세지 않게).</summary>
    internal bool SuppressSelectionNotify { get; set; }

    /// <summary>스캔 본체(버튼 · 자동 스캔 공용). 경로가 없으면 경고하고 끝난다.</summary>
    public async Task ScanAsync()
    {
        var path = Path.Trim();
        if (!Directory.Exists(path))
        {
            _dialogs.ShowWarning("경로가 존재하지 않습니다:\n" + path, "스캔");
            return;
        }
        _storeRoot(path);   // 이 화면에서 바꾼 경로도 단일 원본에 반영
        Summary = _scanningText;
        Items.Clear();
        try
        {
            var items = await Task.Run(() => _scan(path));
            foreach (var it in items) Items.Add(it);
            HookSelection(items);
            View.Refresh();
            RefreshSummary();
            _selectionChanged();
        }
        catch (Exception ex)
        {
            Summary = "스캔 오류: " + ex.Message;
            _dialogs.ShowError(ex.Message, _errorTitle);
        }
    }

    /// <summary>요약 문구를 다시 만든다.</summary>
    public void RefreshSummary() => Summary = _summarize(this);

    /// <summary>폴더 고르기 창으로 루트 경로를 바꾼다. 기존 경로가 유효하면 그곳에서 연다.</summary>
    private void PickFolder()
    {
        var picked = _dialogs.PickFolder(_folderTitle, Directory.Exists(Path) ? Path : DefaultPickRoot);
        if (picked != null) Path = picked;
    }

    /// <summary>
    /// 보이는 항목만 선택 상태를 바꾼다. 필터로 가려진 항목은 건드리지 않고,
    /// 선택할 때는 이관 가능한(필수 파일이 있는) 항목만 켠다.
    /// </summary>
    private void SetSelection(bool value)
    {
        SuppressSelectionNotify = true;
        try
        {
            foreach (var it in Items)
            {
                if (!IsVisible(it)) continue;          // 화면에 없는 항목은 제외
                if (value && !it.IsReady) continue;    // 필수 파일이 없으면 선택 불가
                it.IsSelected = value;
            }
        }
        finally
        {
            SuppressSelectionNotify = false;
        }
        _selectionChanged();
    }

    /// <summary>스캔 결과에 선택 변경 알림을 연결해 상단 카운트를 실시간 갱신한다.</summary>
    private void HookSelection(IEnumerable<ExtractItem> items)
    {
        foreach (var it in items)
        {
            it.PropertyChanged += (_, ev) =>
            {
                if (ev.PropertyName == nameof(ExtractItem.IsSelected) && !SuppressSelectionNotify)
                    _selectionChanged();
            };
        }
    }
}
