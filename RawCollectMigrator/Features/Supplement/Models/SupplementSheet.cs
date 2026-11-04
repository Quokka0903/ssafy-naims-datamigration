namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>
/// 보조정보.alg 전체 스키마. Main 프로젝트 Features/Supplement/SupplementModels.cs 이식.
/// </summary>
public sealed class SupplementSheet
{
    /// <summary>임무정보 헤더(진수체계/진수함정/임무일자/해역 등). RECORDING_* 컬럼의 원천.</summary>
    public SupplementMissionInfo MissionInfo { get; set; } = new();
    /// <summary>수록매체(Recmedia) 목록. 각 매체는 여러 레코드 구간을 포함.</summary>
    public List<SupplementRecmedia> Recmedia { get; } = new();

    /// <summary>세트(관측 회차) 개수. 아래 정보 리스트들의 SetIndex 범위와 대응.</summary>
    public int SetCount { get; set; }

    /// <summary>세트별 항해·해양환경 정보(위치/심도/수온 등).</summary>
    public List<SupplementNaviSeaInfo> NaviSeaInfos { get; } = new();
    /// <summary>세트별 소음원(자함 기계 소음) 정보.</summary>
    public List<SupplementNoiseInfo> NoiseInfos { get; } = new();
    /// <summary>세트별 표적 정보.</summary>
    public List<SupplementTargetInfo> TargetInfos { get; } = new();
    /// <summary>세트별 협대역(Narrow Band) 탐지 정보.</summary>
    public List<SupplementNbDetectionInfo> NbDetectionInfos { get; } = new();
}
