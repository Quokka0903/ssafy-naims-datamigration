using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Data;
using System.Runtime.CompilerServices;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// 소스 DB(구 NAIMS = 기준식별 DB) → 타겟 DB(NAIMS2) 테이블 매핑 한 건.
/// 확장 영역에서 컬럼 스키마 + 상위 N행 샘플을 로드해 전시한다.
/// </summary>
public sealed class TableMapItem : INotifyPropertyChanged
{
    public string Category    { get; init; } = "";
    public string SourceTable { get; init; } = "";
    public string TargetTable { get; init; } = "";
    public string Note        { get; init; } = "";

    /// <summary>이 테이블이 참조하는 외부 파일 종류(파일명 컬럼만 DB에 있고 실체는 파일시스템).</summary>
    public SnippetFileKind FileKind { get; init; } = SnippetFileKind.None;

    /// <summary>파일명 컬럼 설명 (UI 전시용).</summary>
    public string FileColumns { get; init; } = "";

    public bool RequiresFiles => FileKind != SnippetFileKind.None;

    public string FileKindText => FileKind switch
    {
        SnippetFileKind.GramAndWav  => ".grm + .wav",
        SnippetFileKind.WavOnly     => ".wav",
        SnippetFileKind.Image       => "이미지",
        SnippetFileKind.CountryFlag => "국기",
        _ => "-"
    };

    /// <summary>CLASSIFICATIONDB 루트 아래에서 이 테이블의 파일이 있는 하위 폴더.</summary>
    public string FileSubFolder => FileKind switch
    {
        SnippetFileKind.GramAndWav or SnippetFileKind.WavOnly => "SNIPPET",
        SnippetFileKind.Image       => "IMAGE",
        SnippetFileKind.CountryFlag => "CTRYIMAGE",
        _ => ""
    };

    /// <summary>실제 SELECT 대상이 될 소스 테이블명 (조합/와일드카드가 아닌 단일 테이블).</summary>
    public string PrimarySourceTable => FirstToken(SourceTable);
    public string PrimaryTargetTable => FirstToken(TargetTable);

    public bool IsCountable => !PrimarySourceTable.Contains('*')
                            && !PrimarySourceTable.Contains('?')
                            && !string.IsNullOrEmpty(PrimarySourceTable);

    private static string FirstToken(string s)
    {
        var t = s.Split('/')[0].Trim();
        int sp = t.IndexOf(' ');
        if (sp > 0) t = t.Substring(0, sp);
        return t;
    }

    // ── 레코드 카운트 ──
    private long? _sourceCount;
    public long? SourceCount
    {
        get => _sourceCount;
        set { if (Set(ref _sourceCount, value)) { OnChanged(nameof(SourceCountText)); OnChanged(nameof(DeltaText)); } }
    }
    public string SourceCountText => _sourceCount?.ToString("N0") ?? (IsCountable ? "?" : "-");

    private long? _targetCount;
    public long? TargetCount
    {
        get => _targetCount;
        set { if (Set(ref _targetCount, value)) { OnChanged(nameof(TargetCountText)); OnChanged(nameof(DeltaText)); } }
    }
    public string TargetCountText => _targetCount?.ToString("N0") ?? (IsCountable ? "?" : "-");

    /// <summary>이관 진척 표시: 타겟이 소스보다 적으면 미이관 건수를 보여준다.</summary>
    public string DeltaText
    {
        get
        {
            if (_sourceCount is not { } s || _targetCount is not { } t) return "";
            if (s == 0 && t == 0) return "둘 다 비어 있음";
            if (t == 0)  return $"미이관 ({s:N0}건)";
            if (t < s)   return $"부족 {s - t:N0}건";
            if (t == s)  return "일치";
            return $"타겟이 {t - s:N0}건 많음";
        }
    }

    // ── 확장 상세 ──
    private bool _isExpanded;
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool DetailLoaded { get; set; }

    private bool _detailLoading;
    public bool DetailLoading { get => _detailLoading; set => Set(ref _detailLoading, value); }

    private string _detailError = "";
    public string DetailError { get => _detailError; set => Set(ref _detailError, value); }

    public ObservableCollection<ColumnInfo> Columns { get; } = new();

    /// <summary>소스 ↔ 타겟 컬럼 대응. ColumnMapper 가 규칙 기반으로 생성.</summary>
    public ObservableCollection<ColumnMapping> ColumnMappings { get; } = new();

    private string _mappingSummary = "";
    public string MappingSummary { get => _mappingSummary; set => Set(ref _mappingSummary, value); }

    private DataView? _sampleView;
    public DataView? SampleView { get => _sampleView; set => Set(ref _sampleView, value); }

    private DataView? _targetSampleView;
    public DataView? TargetSampleView { get => _targetSampleView; set => Set(ref _targetSampleView, value); }

    private string _sampleSummary = "";
    public string SampleSummary { get => _sampleSummary; set => Set(ref _sampleSummary, value); }

    /// <summary>레코드 열람 시 가져올 행 수.</summary>
    private int _rowLimit = 50;
    public int RowLimit { get => _rowLimit; set => Set(ref _rowLimit, value); }

    /// <summary>좌측 목록 표시용 라벨.</summary>
    public string ListLabel => $"{SourceTable}";
    public string ListSubLabel => IsCountable
        ? $"→ {TargetTable}"
        : $"→ {TargetTable}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        OnChanged(name);
        return true;
    }
    private void OnChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
