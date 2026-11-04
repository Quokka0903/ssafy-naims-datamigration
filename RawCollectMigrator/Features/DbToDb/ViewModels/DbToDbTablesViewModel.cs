using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.IO;
using System.Windows.Data;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>DB→DB 화면의 테이블 열람: 매핑 목록 · 행수 · CLASSIFICATION 루트 · 컬럼 매핑 · 레코드 · 동반 파일 대조.</summary>
public sealed class DbToDbTablesViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly IDbToDbWindows _windows;
    private readonly Func<bool> _useDecryption;
    private readonly CryptoContext _viewCrypto;
    private readonly Func<Task> _refreshCrypto;
    /// <summary>테이블별 리졸버 캐시 — 파일명 인덱스를 재사용하기 위함.</summary>
    private readonly Dictionary<string, SnippetFileResolver> _resolvers = new();
    /// <summary>루트 점검을 다시 부르면 이전 백그라운드 점검 결과를 버리기 위한 세대 번호.</summary>
    private int _probeVersion;
    private TableMapItem? _current;

    private static AppSession Session => AppSession.Current;
    private static DbProviderKind SourceKind => Session.SourceKind;
    private static DbConnectionMode SourceMode => Session.SourceMode;
    private static string SrcConn => Session.SourceConn.Trim();
    private static string DstConn => Session.TargetConn.Trim();
    private string _classificationRoot = "";
    private string _rootProbeInfo = "";
    private string _countSummary = "테이블을 선택하세요";
    private string _mappingSummaryText = "";
    private string _srcRowInfo = "";
    private string _tgtRowInfo = "";
    private string _fileCheckInfo = "";
    private int _rowLimit = 50;
    private bool _showOrphans;
    private SnippetFileRow? _selectedFile;

    /// <summary>테이블 매핑 목록(좌측). <see cref="MapView"/> 가 Category 로 묶어 보여 준다.</summary>
    public ObservableCollection<TableMapItem> Map { get; } = new();
    public ICollectionView MapView { get; private set; } = null!;

    /// <summary>선택 테이블의 동반 파일 대조 결과.</summary>
    public ObservableCollection<SnippetFileRow> Files { get; } = new();

    /// <summary>표시 행 수 후보.</summary>
    public IReadOnlyList<int> RowLimits { get; } = new[] { 10, 50, 200, 1000 };

    public ICommand ReloadMapCommand { get; private set; } = null!;
    public ICommand LoadCountsCommand { get; private set; } = null!;
    public ICommand PickRootCommand { get; private set; } = null!;
    public ICommand ReloadSourceRowsCommand { get; private set; } = null!;
    public ICommand ReloadTargetRowsCommand { get; private set; } = null!;
    public ICommand CheckFilesCommand { get; private set; } = null!;
    public ICommand OpenGramPreviewCommand { get; private set; } = null!;

    /// <summary>
    /// 스니펫·영상 파일 루트(CLASSIFICATIONDB) — 유일한 파일 출처다. 직접 고쳐도 리졸버 인덱스 캐시를 버리고,
    /// AppSession(단일 원본)에 즉시 반영하고, 접근성을 다시 점검한다.
    /// </summary>
    public string ClassificationRoot
    {
        get => _classificationRoot;
        set
        {
            if (!SetProperty(ref _classificationRoot, value)) return;
            _resolvers.Clear();   // 경로가 바뀌면 인덱스 캐시 폐기
            Session.ClassificationRoot = value.Trim();
            ProbeRoot();
        }
    }

    public string RootProbeInfo { get => _rootProbeInfo; private set => SetProperty(ref _rootProbeInfo, value); }
    public string CountSummary { get => _countSummary; private set => SetProperty(ref _countSummary, value); }

    /// <summary>좌측에서 고른 테이블. 고르면 작업 패널이 열리고, 처음이면 컬럼 매핑 · 레코드를 읽는다.</summary>
    public TableMapItem? SelectedTable
    {
        get => _current;
        set
        {
            if (value == null || ReferenceEquals(value, _current)) return;
            _current = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(WorkspaceTitle));
            OnPropertyChanged(nameof(WorkspaceSubtitle));
            _ = OnTableSelectedAsync(value);
        }
    }

    public bool HasSelection => _current != null;

    public string WorkspaceTitle => _current is { } m ? $"{m.SourceTable}   →   {m.TargetTable}" : "";

    public string WorkspaceSubtitle => _current is { } m
        ? $"[{m.Category}]  {m.Note}" + (m.RequiresFiles ? $"   |  동반 파일: {m.FileKindText} ({m.FileColumns})" : "")
        : "";

    public string MappingSummaryText { get => _mappingSummaryText; private set => SetProperty(ref _mappingSummaryText, value); }
    public string SrcRowInfo { get => _srcRowInfo; private set => SetProperty(ref _srcRowInfo, value); }
    public string TgtRowInfo { get => _tgtRowInfo; private set => SetProperty(ref _tgtRowInfo, value); }
    public string FileCheckInfo { get => _fileCheckInfo; private set => SetProperty(ref _fileCheckInfo, value); }

    /// <summary>표시 행 수. 바꾸면 선택 테이블의 소스 레코드를 다시 읽는다.</summary>
    public int RowLimit
    {
        get => _rowLimit;
        set
        {
            if (SetProperty(ref _rowLimit, value) && _current != null) _ = LoadSourceRowsAsync(_current);
        }
    }

    /// <summary>디스크에 있으나 DB가 참조하지 않는 파일도 목록에 표시.</summary>
    public bool ShowOrphans { get => _showOrphans; set => SetProperty(ref _showOrphans, value); }

    /// <summary>파일 목록에서 고른 행(.grm 미리보기에 쓴다).</summary>
    public SnippetFileRow? SelectedFile { get => _selectedFile; set => SetProperty(ref _selectedFile, value); }

    /// <param name="dialogs">메시지 · 폴더 고르기 창구.</param>
    /// <param name="windows">하위 창 창구(그램 미리보기).</param>
    /// <param name="useDecryption">'복호화 불러오기' 가 켜졌는지.</param>
    /// <param name="viewCrypto">미리보기 전/후 전시에 쓰는 복호화 컨텍스트(부모와 공유).</param>
    /// <param name="refreshCrypto">복호화 컨텍스트를 확인하고 규칙 문구를 갱신하는 함수(부모가 맡는다).</param>
    public DbToDbTablesViewModel(IDialogService dialogs, IDbToDbWindows windows, Func<bool> useDecryption,
                                 CryptoContext viewCrypto, Func<Task> refreshCrypto)
    {
        _dialogs = dialogs;
        _windows = windows;
        _useDecryption = useDecryption;
        _viewCrypto = viewCrypto;
        _refreshCrypto = refreshCrypto;

        var view = new CollectionViewSource { Source = Map };
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TableMapItem.Category)));
        MapView = view.View;

        ReloadMapCommand = new RelayCommand(ReloadMap);
        LoadCountsCommand = new AsyncRelayCommand(LoadCountsAsync);
        PickRootCommand = new RelayCommand(PickRoot);
        ReloadSourceRowsCommand = new AsyncRelayCommand(
            () => _current != null ? LoadSourceRowsAsync(_current) : Task.CompletedTask);
        ReloadTargetRowsCommand = new AsyncRelayCommand(LoadTargetRowsAsync);
        CheckFilesCommand = new AsyncRelayCommand(CheckFilesAsync);
        OpenGramPreviewCommand = new RelayCommand(OpenGramPreview);
        ReloadMap();
    }

    /// <summary>매핑 목록을 기본값으로 되돌리고 작업 패널을 감춘다. 선택 상태·상세 로드 결과가 초기화된다.</summary>
    private void ReloadMap()
    {
        Map.Clear();
        foreach (var m in TableMapRegistry.Defaults()) Map.Add(m);
        _current = null;
        OnPropertyChanged(nameof(SelectedTable));
        OnPropertyChanged(nameof(HasSelection));
    }

    // ── CLASSIFICATION 루트 ──

    private void PickRoot()
    {
        var cur = ClassificationRoot.Trim();
        var picked = _dialogs.PickFolder("CLASSIFICATIONDB 폴더 선택",
            Directory.Exists(cur) ? cur : @"\\192.168.111.165\naims_share\MSU");
        if (picked != null) ClassificationRoot = picked;   // setter 가 캐시 폐기·재점검을 맡는다
    }

    /// <summary>
    /// 테이블 종류에 맞는 파일 폴더 하나(CLASSIFICATIONDB\{SNIPPET|IMAGE|CTRYIMAGE})의 리졸버.
    /// [NAIMS-ISSUE:SNIPPET-ROOTS] 예전의 1~3순위 폴백은 폐지됐다 — 파일 출처가 흐려지고
    /// 원음 폴더의 동명 파일을 오탐할 수 있었기 때문.
    /// </summary>
    private SnippetFileResolver ResolverFor(TableMapItem m)
    {
        var root = ClassificationRoot.Trim();
        var sub = m.FileSubFolder;
        var primary = string.IsNullOrEmpty(sub) ? root : Path.Combine(root, sub);

        if (_resolvers.TryGetValue(primary, out var cached)) return cached;
        var r = new SnippetFileResolver(new[] { new SnippetFileResolver.RootSpec("CLASSIFICATION", primary) });
        _resolvers[primary] = r;
        return r;
    }

    /// <summary>
    /// CLASSIFICATIONDB 하위 폴더(SNIPPET/IMAGE/CTRYIMAGE) 현황을 표시한다.
    /// NAS 재귀 파일 카운트는 백그라운드에서 하고, 진행 중 다시 불리면 이전 결과는 버린다.
    /// </summary>
    public async void ProbeRoot()
    {
        int ver = ++_probeVersion;   // 이 호출의 세대 — 뒤늦은 결과는 버린다
        var root = ClassificationRoot.Trim();
        RootProbeInfo = "CLASSIFICATIONDB 접근성 점검 중…";

        string text;
        try { text = await Task.Run(() => DescribeRoot(root)); }
        catch (Exception ex) { text = "루트 점검 실패: " + ex.Message; }

        if (ver == _probeVersion) RootProbeInfo = text;
    }

    private static string DescribeRoot(string root)
    {
        var parts = new List<string>();
        if (!Directory.Exists(root))
        {
            parts.Add("⚠ CLASSIFICATIONDB 접근 불가");
        }
        else
        {
            foreach (var sub in new[] { "SNIPPET", "IMAGE", "CTRYIMAGE" })
            {
                var p = Path.Combine(root, sub);
                if (Directory.Exists(p))
                {
                    int n = 0;
                    try { n = Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Count(); }
                    catch { /* 셀 수 없으면 0 으로 보인다 */ }
                    parts.Add($"{sub} {n}개");
                }
                else parts.Add($"{sub}(없음)");
            }
        }
        return string.Join("  ·  ", parts) + "    (스니펫·영상 파일은 이 폴더에서만 찾습니다)";
    }

    // ── 전체 카운트 조회 ──

    /// <summary>
    /// 카운트 가능한 테이블마다 소스·타겟 행수를 조회하고, 성공/실패 개수와 합계를 요약한다.
    /// 타겟이 미확정("(...)")이면 타겟 카운트는 건너뛴다.
    /// </summary>
    public async Task LoadCountsAsync()
    {
        var kind = SourceKind;
        CountSummary = "카운트 조회 중...";
        int ok = 0, miss = 0;

        foreach (var m in Map)
        {
            if (!m.IsCountable) { m.SourceCount = null; m.TargetCount = null; continue; }

            m.SourceCount = await TableInspector.TryGetRowCountAsync(kind, SourceMode, SrcConn, m.PrimarySourceTable);
            m.TargetCount = m.PrimaryTargetTable.StartsWith('(')
                ? null
                : await TableInspector.TryGetRowCountAsync(DbProviderKind.MsSql, DbConnectionMode.Direct, DstConn, m.PrimaryTargetTable);

            if (m.SourceCount.HasValue) ok++; else miss++;
        }

        long srcTotal = Map.Sum(m => m.SourceCount ?? 0);
        long tgtTotal = Map.Sum(m => m.TargetCount ?? 0);
        CountSummary =
            $"{DbProvider.DisplayName(kind)} → MsSQL | 조회 성공 {ok} / 실패 {miss}\n" +
            $"소스 합계 {srcTotal:N0}건 · 타겟 합계 {tgtTotal:N0}건";
    }

    // ── 테이블 선택 ──

    private async Task OnTableSelectedAsync(TableMapItem m)
    {
        MappingSummaryText = m.MappingSummary;
        Files.Clear();
        FileCheckInfo = m.RequiresFiles
            ? "「파일 존재 확인」을 눌러 스니펫 루트에서 실제 파일을 조회합니다."
            : "이 테이블은 동반 파일이 없습니다.";

        if (!m.DetailLoaded)
        {
            m.DetailLoaded = true;
            await LoadMappingAsync(m);
        }
    }

    /// <summary>선택 테이블의 컬럼 매핑 + 소스 레코드를 읽는다.</summary>
    private async Task LoadMappingAsync(TableMapItem m)
    {
        m.DetailLoading = true;
        MappingSummaryText = "컬럼 스키마 조회 중...";
        try
        {
            m.MappingSummary = await BuildMappingAsync(m);
            MappingSummaryText = m.MappingSummary;
            if (m.Columns.Count > 0) await LoadSourceRowsAsync(m);
        }
        catch (Exception ex)
        {
            m.MappingSummary = "매핑 로드 실패: " + ex.Message;
            MappingSummaryText = m.MappingSummary;
        }
        finally
        {
            m.DetailLoading = false;
        }
    }

    /// <summary>소스 · 타겟 스키마를 읽어 컬럼 대응을 채우고 요약 문구를 돌려준다. 소스를 못 읽으면 컬럼은 비어 있다.</summary>
    private static async Task<string> BuildMappingAsync(TableMapItem m)
    {
        if (!m.IsCountable) return "단일 테이블이 아니어서 자동 매핑을 지원하지 않습니다.";

        var srcCols = await TableInspector.GetColumnsAsync(SourceKind, SourceMode, SrcConn, m.PrimarySourceTable);
        if (srcCols.Count == 0) return $"소스 테이블 '{m.PrimarySourceTable}' 을(를) 찾을 수 없거나 접근 불가.";

        var tgtCols = m.PrimaryTargetTable.StartsWith('(')
            ? new List<ColumnInfo>()
            : await TableInspector.GetColumnsAsync(DbProviderKind.MsSql, DbConnectionMode.Direct, DstConn, m.PrimaryTargetTable);

        m.Columns.Clear();
        foreach (var c in srcCols) m.Columns.Add(c);

        var mappings = ColumnMapper.Build(srcCols, tgtCols, m.PrimarySourceTable);
        m.ColumnMappings.Clear();
        foreach (var mp in mappings) m.ColumnMappings.Add(mp);

        int exact   = mappings.Count(x => x.Status == MappingStatus.Exact);
        int rename  = mappings.Count(x => x.Status == MappingStatus.Renamed);
        int srcOnly = mappings.Count(x => x.Status == MappingStatus.SourceOnly);
        int tgtOnly = mappings.Count(x => x.Status == MappingStatus.TargetOnly);

        return tgtCols.Count == 0
            ? $"소스 {srcCols.Count}컬럼 — 타겟 테이블 미확정이라 대응을 계산할 수 없습니다."
            : $"소스 {srcCols.Count}컬럼 · 타겟 {tgtCols.Count}컬럼  |  "
              + $"일치 {exact} · 이름변경 {rename} · 소스에만 {srcOnly} · 타겟에만 {tgtOnly}";
    }

    // ── 레코드 열람 ──

    /// <summary>
    /// 선택 테이블의 소스 레코드 샘플을 읽는다. 암호화 컬럼이 있는 테이블이면 복호화 규칙을 확인해
    /// 규칙이 있으면 (암호문)/(복호) 전·후를 나란히 보여 주고, 없으면 이름 컬럼을 숨긴 채 안내를 덧붙인다.
    /// 조회 중 다른 테이블을 골랐으면 화면 문구는 건드리지 않는다.
    /// </summary>
    private async Task LoadSourceRowsAsync(TableMapItem m)
    {
        if (!m.IsCountable)
        {
            if (ReferenceEquals(_current, m)) SrcRowInfo = "조회 불가";
            return;
        }

        int limit = RowLimit;
        SrcRowInfo = "조회 중...";
        try
        {
            var (dt, suffix) = await ReadSourceSampleAsync(m, limit);
            m.SampleView = dt.DefaultView;
            if (ReferenceEquals(_current, m))
                SrcRowInfo = $"{dt.Rows.Count}행 × {dt.Columns.Count}컬럼 (상위 {limit}행)" + suffix;
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_current, m)) SrcRowInfo = "소스 레코드 조회 실패: " + ex.Message;
        }
    }

    private async Task<(DataTable Table, string Suffix)> ReadSourceSampleAsync(TableMapItem m, int limit)
    {
        // [찾기:복호토글] '복호화 불러오기'가 꺼져 있으면 복호화하지 않고 원문 그대로 조회한다.
        bool wantsDecrypt = _useDecryption() && CryptoContext.RequiresDecryption(SourceKind, m.PrimarySourceTable);
        if (!wantsDecrypt)
            return (await TableInspector.GetSampleAsync(SourceKind, SourceMode, SrcConn, m.PrimarySourceTable, top: limit, maxColumns: 0),
                    " (바이너리 컬럼 제외)");

        await _refreshCrypto();
        if (_viewCrypto.CanDecrypt)
            return (await TableInspector.GetDecryptedSampleAsync(SourceKind, SourceMode, SrcConn, m.PrimarySourceTable, _viewCrypto, top: limit),
                    "  ·  암호화 컬럼: (암호문)/(복호) 전·후 전시");

        return (await TableInspector.GetSampleAsync(SourceKind, SourceMode, SrcConn, m.PrimarySourceTable, top: limit, maxColumns: 0),
                "  ·  ⚠ 복호화 규칙 없음 — 이름 컬럼 숨김. [🔐 Oracle 암호화 추출] 후 다시 조회하세요.");
    }

    /// <summary>선택 테이블의 타겟 레코드 샘플을 읽는다. 타겟이 미확정("(...)")이면 조회하지 않는다.</summary>
    private async Task LoadTargetRowsAsync()
    {
        if (_current is not { } m) return;
        if (m.PrimaryTargetTable.StartsWith('('))
        {
            TgtRowInfo = "타겟 테이블이 확정되지 않았습니다.";
            return;
        }

        TgtRowInfo = "조회 중...";
        try
        {
            var dt = await TableInspector.GetSampleAsync(
                DbProviderKind.MsSql, DbConnectionMode.Direct, DstConn, m.PrimaryTargetTable, top: RowLimit, maxColumns: 0);
            m.TargetSampleView = dt.DefaultView;
            if (ReferenceEquals(_current, m))
                TgtRowInfo = $"{dt.Rows.Count}행 × {dt.Columns.Count}컬럼 (바이너리 컬럼 제외)";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_current, m)) TgtRowInfo = "타겟 레코드 조회 실패: " + ex.Message;
        }
    }

    // ── 동반 파일 대조 (DB ↔ 디스크 양방향) ──

    /// <summary>
    /// 선택 테이블의 동반 파일을 DB↔디스크 양방향으로 대조한다. 스키마에서 *FILENAME 컬럼을 찾아
    /// 전체 레코드가 참조하는 파일을 확인하고, 옵션이 켜져 있으면 고아 파일도 나열한다.
    /// 대조 중 다른 테이블을 골랐으면 늦은 결과는 버린다.
    /// </summary>
    private async Task CheckFilesAsync()
    {
        if (_current is not { } m) return;
        if (!m.RequiresFiles)
        {
            FileCheckInfo = "이 테이블은 동반 파일이 없습니다.";
            return;
        }

        var resolver = ResolverFor(m);
        FileCheckInfo = "대조 중... (폴더가 크면 첫 조회에 시간이 걸립니다)";
        Files.Clear();
        try
        {
            var cols = await TableInspector.GetColumnsAsync(SourceKind, SourceMode, SrcConn, m.PrimarySourceTable);
            var (idCol, nameCols) = SnippetFileAudit.FindColumns(cols);
            if (nameCols.Count == 0)
            {
                if (ReferenceEquals(_current, m)) FileCheckInfo = "파일명 컬럼(*FILENAME)을 찾지 못했습니다.";
                return;
            }

            // 전체 레코드를 대상으로 대조한다(행 수 제한과 무관).
            var dt = await TableInspector.GetSampleAsync(
                SourceKind, SourceMode, SrcConn, m.PrimarySourceTable, top: 100000, maxColumns: 0);
            bool includeOrphans = ShowOrphans;
            var rows = await Task.Run(() => SnippetFileAudit.Probe(dt, idCol, nameCols, resolver, includeOrphans));

            if (!ReferenceEquals(_current, m)) return;   // 다른 테이블 목록에 섞임 방지
            foreach (var f in rows) Files.Add(f);
            FileCheckInfo = SnippetFileAudit.Summarize(rows, includeOrphans);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_current, m)) FileCheckInfo = "파일 대조 실패: " + ex.Message;
        }
    }

    /// <summary>그램 미리보기 창을 연다. 파일 목록에서 .grm 을 고른 상태면 그 경로를 미리 채워 준다.</summary>
    private void OpenGramPreview()
    {
        string? path = SelectedFile is { Exists: true } f &&
                       f.FileName.EndsWith(".grm", StringComparison.OrdinalIgnoreCase)
            ? f.FullPath : null;
        _windows.ShowGramPreview(path);
    }
}
