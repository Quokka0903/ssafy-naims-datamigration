using System.ComponentModel;
using System.Data;
using System.Runtime.CompilerServices;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Views;

/// <summary>결과 창의 탭 하나 = 이관된 테이블 하나. 좌우 레코드는 탭 선택 시 채워진다.</summary>
public sealed class ResultTabItem : INotifyPropertyChanged
{
    public TableResult Result { get; }

    public ResultTabItem(TableResult result)
    {
        Result = result;
        _statsText = BuildStats(null);
    }

    public string Header      => $"{Result.Source}  →  {Result.Target}";

    // 콤보 상자가 DisplayMemberPath 를 못 살릴 때가 있어(테마 템플릿) 형식 이름이 그대로 떴다.
    // 표시 이름은 객체 자신이 알고 있어야 한다 — 화면 설정에 기대지 않는다.
    public override string ToString() => Header;
    public string TargetLabel => $"→ {Result.Target}";
    public string StatusIcon  => Result.Blocked ? "⛔" : Result.Errors.Count > 0 ? "⚠" : "✅";
    public bool   HasErrors   => Result.Errors.Count > 0;

    public string ErrorsText =>
        string.Join(Environment.NewLine, Result.Errors.Take(20))
        + (Result.Errors.Count > 20 ? $"{Environment.NewLine}… 외 {Result.Errors.Count - 20}건" : "");

    /// <summary>레코드를 이미 조회했는지 (탭 최초 선택 시 1회만 로드).</summary>
    public bool Loaded { get; set; }

    /// <summary>셀 동기화용 컬럼 대응(소스→타겟 / 타겟→소스). 실제 그리드에 있는 컬럼만 담는다.</summary>
    public Dictionary<string, string> SrcToTgtCol { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> TgtToSrcCol { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ColumnMapper 결과에서 좌우 DataTable 에 실존하는 컬럼 짝만 골라 동기화 사전을 만든다.</summary>
    public void BuildColumnMaps(List<ColumnMapping> maps, DataTable src, DataTable tgt)
    {
        SrcToTgtCol.Clear();
        TgtToSrcCol.Clear();
        foreach (var m in maps)
        {
            if (m.Status is not (MappingStatus.Exact or MappingStatus.Renamed)) continue;
            if (!src.Columns.Contains(m.SourceName) || !tgt.Columns.Contains(m.TargetName)) continue;
            if (!SrcToTgtCol.ContainsKey(m.SourceName)) SrcToTgtCol[m.SourceName] = m.TargetName;
            if (!TgtToSrcCol.ContainsKey(m.TargetName)) TgtToSrcCol[m.TargetName] = m.SourceName;
        }
    }

    private DataView? _sourceView;
    public DataView? SourceView { get => _sourceView; set => Set(ref _sourceView, value); }

    private DataView? _targetView;
    public DataView? TargetView { get => _targetView; set => Set(ref _targetView, value); }

    private string _mappingSummary = "탭을 선택하면 좌우 레코드를 조회합니다.";
    public string MappingSummary { get => _mappingSummary; set => Set(ref _mappingSummary, value); }

    private string _statsText;
    public string StatsText { get => _statsText; set => Set(ref _statsText, value); }

    /// <summary>이관 후 타겟 행수를 반영해 건수 요약(검산 포함)을 갱신한다.</summary>
    public void RefreshStats(long? targetRowsNow) => StatsText = BuildStats(targetRowsNow);

    private string BuildStats(long? targetRowsNow)
    {
        var r = Result;
        if (r.Blocked) return "⛔ 차단됨 — " + (r.Errors.FirstOrDefault() ?? "");

        int handled = r.Inserted + r.Reused + r.Skipped;
        string check = r.SourceRows == handled
            ? "검산 일치 (소스 = 적재+재사용+건너뜀)"
            : $"검산 불일치 — 소스 {r.SourceRows:N0} ≠ 처리 {handled:N0}";

        var s = $"소스 {r.SourceRows:N0}  ·  적재 {r.Inserted:N0}  ·  재사용 {r.Reused:N0}  ·  건너뜀 {r.Skipped:N0}"
              + (r.Errors.Count > 0 ? $"  ·  오류 {r.Errors.Count:N0}" : "")
              + $"   |   {check}";
        if (targetRowsNow.HasValue) s += $"   |   이관 후 타겟 {targetRowsNow.Value:N0}행";
        return s;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
