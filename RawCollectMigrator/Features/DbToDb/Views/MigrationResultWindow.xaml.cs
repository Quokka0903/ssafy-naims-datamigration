using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.DbToDb.ViewModels;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Views;

// [찾기:이관결과창] 실제 이관(Commit) 성공 직후 뜨는 소스↔타겟 레코드 대조 창
/// <summary>
/// 실제 이관(커밋) 성공 직후 뜨는 결과 창. 이관된 테이블마다 탭 하나 —
/// 좌측(소스 레코드)과 우측(이관 완료된 타겟 레코드)을 나란히 전시한다.
/// 행 짝은 이번 실행이 기록한 (소스 PK → 타겟 RECORD_ID) 매핑으로 맞추므로
/// 같은 인덱스의 좌우 행이 "무엇이 무엇으로 옮겨졌는지"다.
/// 셀 선택·호버는 컬럼 매핑 규칙(ColumnMapper)으로 상대편 셀과 동기화된다.
/// </summary>
public partial class MigrationResultWindow : Window
{

    // ContentTemplate 는 탭 전환 시 재사용되는 단일 인스턴스라 그리드도 각 1개다.
    private DataGrid? _srcGrid, _tgtGrid;
    private bool _syncing;

    // [디자인 표준 §7] 코드가 칠하는 색도 테마 키에서 읽는다(Themes/Naims2.Colors.xaml). 키가 없을 때만 같은 값으로 폴백.
    private static readonly Brush HoverBrush = ThemeBrush("W2.PairHover.3F5F3F", 0x3f, 0x5f, 0x3f);

    private static Brush ThemeBrush(string key, byte r, byte g, byte b) =>
        Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(Color.FromRgb(r, g, b));

    /// <param name="report">방금 끝난 이관의 테이블별 집계(ID 짝 포함).</param>
    /// <param name="opt">실행에 쓴 옵션 — 레코드·행수 재조회용 접속 정보를 재사용한다.</param>
    public MigrationResultWindow(MigrationReport report, DbToDbOptions opt)
    {
        InitializeComponent();
        ViewModel = new MigrationResultViewModel(report, opt, new WpfDialogService(() => this),
            (srcTable, srcPk, tgtTable, tgtId) => OpenPreview(opt, srcTable, srcPk, tgtTable, tgtId));
        DialogViewModel.Attach(this, ViewModel);
        Loaded += async (_, _) => await ViewModel.InitializeAsync();
    }

    public MigrationResultViewModel ViewModel { get; }

    /// <summary>레코드 미리보기 창을 띄운다(모달 아님 — 결과 창을 보면서 함께 본다).</summary>
    private void OpenPreview(DbToDbOptions opt, string sourceTable, long sourcePk, string targetTable, long targetId)
    {
        try
        {
            new RecordPreviewWindow(opt, sourceTable, sourcePk, targetTable, targetId)
            { Owner = this }.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "미리보기를 열지 못했습니다: " + ex.Message);
        }
    }

    // ══════════ 셀 선택·호버 동기화 ══════════

    private void OnGridLoaded(object sender, RoutedEventArgs e)
    {
        var g = (DataGrid)sender;
        if (g.Name == "SrcGrid") _srcGrid = g; else _tgtGrid = g;
    }

    /// <summary>셀 선택 시 상대편 그리드의 (같은 행 인덱스, 매핑 컬럼) 셀을 선택하고 화면에 보이게 한다.</summary>
    private void OnCellsChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (_syncing) return;
        var grid = (DataGrid)sender;
        var other = ReferenceEquals(grid, _srcGrid) ? _tgtGrid : _srcGrid;
        if (other == null || Tabs.SelectedItem is not ResultTabItem tab) return;
        if (grid.SelectedCells.Count == 0) return;

        var cell = grid.SelectedCells[0];
        if (cell.Column == null || cell.Item == null) return;

        int rowIdx = grid.Items.IndexOf(cell.Item);
        _syncing = true;
        try
        {
            other.SelectedCells.Clear();
            if (rowIdx < 0 || rowIdx >= other.Items.Count) return;

            var otherItem = other.Items[rowIdx];
            var otherCol = MapColumn(tab, grid, other, cell.Column);
            if (otherCol != null)
            {
                var info = new DataGridCellInfo(otherItem, otherCol);
                other.SelectedCells.Add(info);
                other.CurrentCell = info;
                other.ScrollIntoView(otherItem, otherCol);
            }
            else
            {
                // 대응 컬럼이 없는(소스에만/타겟에만) 셀 — 행 위치만 맞춰준다.
                other.ScrollIntoView(otherItem);
            }
        }
        finally { _syncing = false; }
    }

    // ══════════ [찾기:호버싱크] 좌우 강조 — 두 탭이 같은 규칙을 쓴다 ══════════
    //   '테이블별 대조' 에만 있던 셀 호버 짝맞춤을 '레코드 매칭' 까지 넓히고, 셀뿐 아니라
    //   <b>행</b>도 함께 강조한다. 좌우로 눈이 오갈 때 "지금 어느 줄을 보고 있나" 가
    //   양쪽에서 동시에 보여야, 나란히 놓인 두 값이 정말 짝인지 확신할 수 있다.
    //
    //   되돌리기는 ClearValue 로 한다 — 로컬값을 지워야 스타일(불일치 색·판정 색)이 되살아난다.
    //   Background 에 원래 색을 되써 넣으면 불일치 표시가 지워진 채로 남는다.

    /// <summary>지금 칠해 둔 것들. 무엇을 칠했든 같은 방법으로 되돌린다.</summary>
    private readonly List<Control> _painted = new();

    private static readonly Brush RowHoverBrush = ThemeBrush("W2.PairHover.2C3A2C", 0x2c, 0x3a, 0x2c);

    /// <summary>좌우 짝 그리드. 두 탭 어느 쪽이든 알아본다.</summary>
    private DataGrid? PeerOf(DataGrid? g) =>
        g == null ? null
        : ReferenceEquals(g, _srcGrid) ? _tgtGrid
        : ReferenceEquals(g, _tgtGrid) ? _srcGrid
        : ReferenceEquals(g, MatchGrid) ? MatchTgtGrid
        : ReferenceEquals(g, MatchTgtGrid) ? MatchGrid
        : null;

    /// <summary>짝 컬럼. 대조 탭은 매핑으로, 매칭 탭은 (소스)/(타겟) 순번으로 찾는다.</summary>
    private DataGridColumn? PeerColumn(DataGrid from, DataGrid to, DataGridColumn col)
    {
        bool isMatchTab = ReferenceEquals(from, MatchGrid) || ReferenceEquals(from, MatchTgtGrid);
        if (isMatchTab) return MatchPeerColumn(from, to, col);
        return Tabs.SelectedItem is ResultTabItem tab ? MapColumn(tab, from, to, col) : null;
    }

    private void Paint(Control? c, Brush brush)
    {
        if (c == null) return;
        c.Background = brush;
        _painted.Add(c);
    }

    private void ClearHover()
    {
        foreach (var c in _painted) c.ClearValue(BackgroundProperty);
        _painted.Clear();
    }

    // [NAIMS-ISSUE:HOVER-EVENTSETTER] 스타일 EventSetter(MouseEnter) 로는 못 잡는다.
    //   MouseEnter/Leave 는 <b>버블링되지 않는 direct 이벤트</b>라, 셀 스타일에 건 EventSetter 가
    //   상황에 따라 걸리지 않는다 — 실측: 대조 탭은 되는데 매칭 탭은 같은 배선인데도 안 됐다.
    //   그리드에서 MouseMove(버블링) 를 받아 <마우스 밑에 무엇이 있는지> 직접 찾으면
    //   스타일·템플릿 사정과 무관하게 항상 같은 결과가 나온다.
    private DataGridCell? _lastHoverCell;
    private DataGridRow? _lastHoverRow;

    private void OnGridHoverLeave(object sender, MouseEventArgs e)
    {
        _lastHoverCell = null; _lastHoverRow = null;
        ClearHover();
    }

    private void OnGridHoverMove(object sender, MouseEventArgs e)
    {
        if (sender is not DataGrid grid) return;

        var src = e.OriginalSource as DependencyObject;
        var cell = FindParent<DataGridCell>(src);
        var row = cell != null ? FindParent<DataGridRow>(cell) : FindParent<DataGridRow>(src);

        // 같은 자리면 다시 칠하지 않는다 — MouseMove 는 픽셀마다 오므로 그냥 두면 깜빡인다.
        if (ReferenceEquals(cell, _lastHoverCell) && ReferenceEquals(row, _lastHoverRow)) return;
        _lastHoverCell = cell; _lastHoverRow = row;

        ClearHover();
        if (row == null) return;

        // 이쪽: 행을 옅게, 그 위에 셀을 진하게.
        Paint(row, RowHoverBrush);
        Paint(cell, HoverBrush);

        var other = PeerOf(grid);
        if (other == null) return;

        int rowIdx = grid.Items.IndexOf(row.Item);
        if (rowIdx < 0 || rowIdx >= other.Items.Count) return;
        if (other.ItemContainerGenerator.ContainerFromIndex(rowIdx) is not DataGridRow peerRow) return;

        Paint(peerRow, RowHoverBrush);

        // 짝 컬럼이 없으면(소스에만/타겟에만) 행까지만 맞춘다 — 없는 짝을 지어내지 않는다.
        if (cell?.Column == null) return;
        var otherCol = PeerColumn(grid, other, cell.Column);
        if (otherCol?.GetCellContent(peerRow)?.Parent is DataGridCell peerCell)
            Paint(peerCell, HoverBrush);
    }

    /// <summary>컬럼 매핑 사전으로 상대편 그리드의 대응 컬럼을 찾는다(자동 생성 컬럼의 Header=컬럼명).</summary>
    private static DataGridColumn? MapColumn(
        ResultTabItem tab, DataGrid from, DataGrid to, DataGridColumn col)
    {
        if (col?.Header is not string name) return null;
        var map = from.Name == "SrcGrid" ? tab.SrcToTgtCol : tab.TgtToSrcCol;
        if (!map.TryGetValue(name, out var otherName)) return null;
        return to.Columns.FirstOrDefault(c => c.Header as string == otherName);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = VisualTreeHelper.GetParent(d);
        }
        return null;
    }

    // [찾기:불일치셀]
    /// <summary>
    /// 셀 색을 칠하려고 표에 실어 둔 표시 컬럼은 화면에서 감춘다.
    /// 사람이 읽을 열이 아니라 화면이 읽을 열이다.
    /// </summary>
    private void OnMatchColumnGenerating(object sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (e.PropertyName == RecordMatchBuilder.ColDiffCells) { e.Cancel = true; return; }

        // [찾기:레코드매칭] 한 표를 좌·우로 가른다. 열 이름이 곧 소속이다.
        //   타겟 쪽 : "…(타겟)" · "타겟 RECORD_ID" · "차이"(어긋난 내용을 적는 칸)
        //   소스 쪽 : 나머지(판정·구분·소스 PK·자연키·"…(소스)")
        bool isTargetColumn =
            e.PropertyName == "차이"
            || e.PropertyName.StartsWith("타겟 ", StringComparison.Ordinal)
            || e.PropertyName.EndsWith("(타겟)", StringComparison.Ordinal);

        bool wantTarget = ReferenceEquals(sender, MatchTgtGrid);
        if (isTargetColumn != wantTarget) e.Cancel = true;
    }

    // [찾기:레코드매칭] 두 표는 같은 행 목록을 보므로 세로 위치가 어긋나면 안 된다.
    //   어긋난 채로 나란히 놓이면 <다른 레코드끼리 견주면서 맞다고 믿게 된다> — 대조 도구에서
    //   가장 나쁜 실패다. 그래서 한쪽이 구르면 다른 쪽도 같은 만큼 구른다.
    private bool _matchSyncing;

    private void OnMatchScroll(object sender, ScrollChangedEventArgs e)
    {
        if (_matchSyncing) return;
        SyncScroll(e, ReferenceEquals(sender, MatchGrid) ? MatchTgtGrid : MatchGrid);
    }

    // [찾기:스크롤동기] 좌우 대조 표는 <가로도> 함께 움직여야 한다.
    //   세로만 맞추면 같은 행을 보면서 서로 다른 컬럼을 보게 된다. 컬럼 순서를 같게 맞춰 놓았는데
    //   한쪽만 옆으로 밀리면, 사람은 나란히 놓인 두 값이 짝이라고 읽는다 — 아니어도 그렇게 읽는다.
    private void OnCompareScroll(object sender, ScrollChangedEventArgs e)
    {
        if (_matchSyncing) return;
        SyncScroll(e, ReferenceEquals(sender, _srcGrid) ? _tgtGrid : _srcGrid);
    }

    private void SyncScroll(ScrollChangedEventArgs e, DataGrid? other)
    {
        if (other == null) return;
        var sv = FindScroll(other);
        if (sv == null) return;

        _matchSyncing = true;
        try
        {
            if (e.VerticalChange != 0) sv.ScrollToVerticalOffset(e.VerticalOffset);
            if (e.HorizontalChange != 0) sv.ScrollToHorizontalOffset(e.HorizontalOffset);
        }
        finally { _matchSyncing = false; }
    }

    // [찾기:레코드매칭] 좌우 <셀>까지 함께 잡는다.
    //   두 표는 같은 행 목록을 공유하고, 열도 (소스)/(타겟) 짝으로 <같은 순서>로 만들어진다.
    //   그래서 짝 열은 "접미사가 같은 열들 중 몇 번째냐" 로 정확히 찾을 수 있다 —
    //   이름으로 맞추려 들면 이름이 바뀐 컬럼(RENAMED)에서 어긋난다.
    //   행만 맞추고 열을 안 맞추면, 사람은 눈으로 가로 위치를 세어 가며 봐야 한다.
    // [찾기:레코드매칭] 동작하는 '테이블별 대조'(OnCellsChanged)와 <같은 순서>로 맞춘다.
    //   앞서 안 먹던 이유 세 가지:
    //     ① CurrentCell 을 읽었다 — SelectedCellsChanged 시점엔 아직 옮겨지지 않아 빈 값일 때가 있다.
    //        선택 사건의 정본은 e/SelectedCells 다.
    //     ② CurrentCell 을 먼저 <설정>했다 — 단일선택 표에서는 그 뒤의 SelectedCells 조작과 부딪친다.
    //        Add → CurrentCell → ScrollIntoView 순서여야 한다.
    //     ③ 스크롤 동기와 <같은 플래그>를 썼다 — 한쪽이 구르는 중이면 셀 동기가 통째로 무시됐다.
    //        막으려는 되먹임이 다르므로 플래그도 따로 둔다.
    private bool _matchCellSyncing;

    private void OnMatchCellsChanged(object sender, SelectedCellsChangedEventArgs e)
    {
        if (_matchCellSyncing || sender is not DataGrid grid) return;
        var other = ReferenceEquals(grid, MatchGrid) ? MatchTgtGrid : MatchGrid;
        if (other == null || grid.SelectedCells.Count == 0) return;

        var cell = grid.SelectedCells[0];
        if (cell.Column == null || cell.Item == null) return;

        int rowIdx = grid.Items.IndexOf(cell.Item);
        _matchCellSyncing = true;
        try
        {
            other.SelectedCells.Clear();
            if (rowIdx < 0 || rowIdx >= other.Items.Count) return;

            var otherItem = other.Items[rowIdx];
            var otherCol = MatchPeerColumn(grid, other, cell.Column);
            if (otherCol != null)
            {
                var info = new DataGridCellInfo(otherItem, otherCol);
                other.SelectedCells.Add(info);
                other.CurrentCell = info;
                other.ScrollIntoView(otherItem, otherCol);
            }
            else
            {
                // 판정·구분·차이처럼 짝이 없는 열이면 행만 맞춘다.
                other.ScrollIntoView(otherItem);
            }
        }
        finally { _matchCellSyncing = false; }
    }

    private const string SrcSuffix = "(소스)", TgtSuffix = "(타겟)";

    /// <summary>같은 짝 순번의 반대편 열을 찾는다. 짝이 없는 열이면 null.</summary>
    private static DataGridColumn? MatchPeerColumn(DataGrid from, DataGrid to, DataGridColumn? col)
    {
        if (col == null) return null;
        string fromSfx = Suffix(col);
        if (fromSfx.Length == 0) return null;
        string toSfx = fromSfx == SrcSuffix ? TgtSuffix : SrcSuffix;

        int idx = 0;
        foreach (var c in from.Columns.OrderBy(c => c.DisplayIndex))
        {
            if (Suffix(c) != fromSfx) continue;
            if (ReferenceEquals(c, col)) break;
            idx++;
        }

        int seen = 0;
        foreach (var c in to.Columns.OrderBy(c => c.DisplayIndex))
        {
            if (Suffix(c) != toSfx) continue;
            if (seen++ == idx) return c;
        }
        return null;
    }

    private static string Suffix(DataGridColumn c)
    {
        var h = c.Header as string ?? "";
        if (h.EndsWith(SrcSuffix, StringComparison.Ordinal)) return SrcSuffix;
        if (h.EndsWith(TgtSuffix, StringComparison.Ordinal)) return TgtSuffix;
        return "";
    }

    private static ScrollViewer? FindScroll(DependencyObject? d)
    {
        if (d == null) return null;
        if (d is ScrollViewer sv) return sv;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var r = FindScroll(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
            if (r != null) return r;
        }
        return null;
    }

    // ══════════ 레코드 미리보기 ══════════
    // [찾기:미리보기]

    /// <summary>
    /// 레코드 매칭 표에서 행을 더블클릭하면 그 레코드의 바이너리를 양쪽 규약으로 그려 본다.
    /// 표의 판정은 "값이 같은가" 까지만 본다 — blob 안이 온전한 그램인지는 그려 봐야 알 수 있다.
    /// </summary>
    private void OnMatchRowActivated(object sender, MouseButtonEventArgs e)
    {
        var picked = MatchGrid.SelectedItem
                     ?? (MatchGrid.CurrentCell.IsValid ? MatchGrid.CurrentCell.Item : null)
                     ?? MatchGrid.CurrentItem
                     ?? MatchTgtGrid.SelectedItem
                     ?? (MatchTgtGrid.CurrentCell.IsValid ? MatchTgtGrid.CurrentCell.Item : null)
                     ?? MatchTgtGrid.CurrentItem;
        ViewModel.PreviewMatchRow(picked as DataRowView);
    }

    /// <summary>
    /// 테이블별 대조 표에서 더블클릭 — 좌우 어느 쪽을 눌러도 같은 짝을 연다.
    ///
    /// PreviewMouseDoubleClick 을 쓰는 이유: DataGridCell 이 마우스 입력을 먼저 처리해
    /// 버블링 MouseDoubleClick 이 DataGrid 까지 올라오지 않는 경우가 있다(실측: 아무 반응 없음).
    /// 터널링 이벤트는 셀보다 먼저 도달하므로 확실히 잡힌다.
    /// </summary>
    private void OnCompareRowActivated(object sender, MouseButtonEventArgs e)
        => ViewModel.PreviewPairAt(RowIndexOf(sender as DataGrid));

    /// <summary>표 머리의 [미리보기] 버튼 — 큰 창으로 연다.</summary>
    private void OnPreviewSelected(object sender, RoutedEventArgs e)
        => ViewModel.PreviewPairAt(RowIndexOf(RowIndexOf(_srcGrid) >= 0 ? _srcGrid : _tgtGrid));

    // ══════════ 행 단위 클릭 → 그 행 아래 인라인 전시 ══════════
    // [찾기:미리보기]
    //   셀 선택(SelectionUnit="Cell")은 좌우 매핑 동기화에 필요하므로 그대로 둔다.
    //   그 위에 '행 단위 선택' 을 얹어, 클릭한 행만 파란 테두리 + 바로 아래에 그림을 펼친다.
    //   매번 팝업을 띄우지 않는 이유 — 표를 훑으며 하나씩 확인하는 작업인데 창이 뜨고 닫히면
    //   흐름이 끊긴다. 큰 화면이 필요할 때만 더블클릭으로 창을 연다.

    /// <summary>지금 펼쳐 둔 행(좌·우 각 1개). 다른 행을 누르면 접는다.</summary>
    private DataGridRow? _openSrcRow, _openTgtRow;

    private void OnRowPicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        var row = FindRow(e.OriginalSource as DependencyObject);
        if (row == null) return;

        var current = ReferenceEquals(grid, _srcGrid) ? _openSrcRow : _openTgtRow;
        bool sameRowAgain = ReferenceEquals(row, current) && row.DetailsVisibility == Visibility.Visible;

        CollapseAll();
        if (sameRowAgain) return;   // 토글 — 화면을 되돌릴 방법이 있어야 한다

        int idx = grid.Items.IndexOf(row.Item);
        if (idx < 0) return;

        // 좌우 같은 순번 행을 함께 펼친다 — 나란히 비교하는 것이 목적이므로.
        OpenRow(_srcGrid, idx, r => _openSrcRow = r);
        OpenRow(_tgtGrid, idx, r => _openTgtRow = r);
        _ = ViewModel.LoadInlinePreviewAsync(idx);
    }

    private static void OpenRow(DataGrid? grid, int idx, Action<DataGridRow?> assign)
    {
        assign(null);
        if (grid == null || idx < 0 || idx >= grid.Items.Count) return;
        grid.ScrollIntoView(grid.Items[idx]);
        grid.UpdateLayout();
        if (grid.ItemContainerGenerator.ContainerFromIndex(idx) is DataGridRow r)
        {
            r.DetailsVisibility = Visibility.Visible;
            assign(r);
        }
    }

    private void CollapseAll()
    {
        if (_openSrcRow != null) { _openSrcRow.DetailsVisibility = Visibility.Collapsed; _openSrcRow = null; }
        if (_openTgtRow != null) { _openTgtRow.DetailsVisibility = Visibility.Collapsed; _openTgtRow = null; }
        ViewModel.ClearPreview();
    }

    /// <summary>클릭 지점에서 위로 올라가며 DataGridRow 를 찾는다.</summary>
    private static DataGridRow? FindRow(DependencyObject? d)
    {
        while (d != null && d is not DataGridRow)
            d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        return d as DataGridRow;
    }

    // [NAIMS-ISSUE:CELL-SELECTION] 이 표들은 SelectionUnit="Cell" 이다(좌우 셀 동기화 때문).
    //   셀 선택 모드에서는 SelectedItem/SelectedIndex 가 채워지지 않아 항상 -1 이 나온다 —
    //   실측: 어느 행을 눌러도 "행을 먼저 선택하세요" 만 떴다.
    //   현재 셀이 가리키는 항목을 Items 에서 찾아 행 번호를 얻는다.
    /// <summary>셀 선택 모드에서도 동작하는 행 번호 찾기. 없으면 -1.</summary>
    private static int RowIndexOf(DataGrid? grid)
    {
        if (grid == null) return -1;
        if (grid.SelectedIndex >= 0) return grid.SelectedIndex;          // 행 선택 모드면 그대로

        var item = grid.CurrentCell.IsValid ? grid.CurrentCell.Item : null;
        if (item == null && grid.SelectedCells.Count > 0) item = grid.SelectedCells[0].Item;
        if (item == null) item = grid.CurrentItem;
        return item == null ? -1 : grid.Items.IndexOf(item);
    }

    /// <summary>레코드 매칭 표의 [미리보기] 버튼.</summary>
    private void OnPreviewSelectedMatch(object sender, RoutedEventArgs e)
    {
        OnMatchRowActivated(MatchGrid, null!);
    }
}
