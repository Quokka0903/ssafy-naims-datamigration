namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>세트별 협대역(Narrow Band) 탐지 정보. 표적별 협대역 분석 결과 목록을 담음.</summary>
public sealed class SupplementNbDetectionInfo
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>협대역 탐지 항목 개수.</summary>
    public int NbDetinfoCount { get; set; }
    /// <summary>협대역 탐지 목록.</summary>
    public List<SupplementNbDetection> NbDetections { get; } = new();
}
