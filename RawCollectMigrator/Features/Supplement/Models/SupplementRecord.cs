namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>수록매체 내 개별 레코드(수록 시간 구간).</summary>
public sealed class SupplementRecord
{
    /// <summary>상위 수록매체 순번(SupplementRecmedia.Index 참조).</summary>
    public int RecmediaIndex { get; set; }
    /// <summary>매체 내 레코드 순번.</summary>
    public int Index { get; set; }
    /// <summary>수록 시작 시각.</summary>
    public string RecordTimeFr { get; set; } = "";
    /// <summary>수록 종료 시각.</summary>
    public string RecordTimeTo { get; set; } = "";
    /// <summary>레코드 비고.</summary>
    public string RecordComment { get; set; } = "";
}
