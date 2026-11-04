namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>소음원 기계 1건(가동 시간·발생 주파수). SupplementNoiseInfo에 종속.</summary>
public sealed class SupplementMachine
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>기계 순번.</summary>
    public int Index { get; set; }
    /// <summary>기계명.</summary>
    public string MachineName { get; set; } = "";
    /// <summary>가동 시작 시각.</summary>
    public string RunTimeFr { get; set; } = "";
    /// <summary>가동 종료 시각.</summary>
    public string RunTimeTo { get; set; } = "";
    /// <summary>발생(특성) 주파수(Hz).</summary>
    public double OccurenceFreq { get; set; }
    /// <summary>기계 비고.</summary>
    public string Comment { get; set; } = "";
}
