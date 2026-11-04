namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>
/// 보조정보.alg 임무정보 헤더 블록. 진수(수록) 체계·함정과 임무 일자/해역을 담으며
/// 신규 DB의 RECORDING_SYSTEM / RECORDING_VESSEL / RECORDING_DATETIME 등에 대응.
/// </summary>
public sealed class SupplementMissionInfo
{
    /// <summary>진수 플랫폼 구분(수상함/잠수함 등).</summary>
    public string DetPlatform { get; set; } = "";
    /// <summary>진수 함정 함급/체계명. RECORDING_SYSTEM 매핑의 입력값(RecordingSystemMapped 참조).</summary>
    public string DetVesselClass { get; set; } = "";
    /// <summary>진수 함정명. RECORDING_VESSEL에 대응.</summary>
    public string DetVesselName { get; set; } = "";
    /// <summary>임무 시작 일자. RECORDING_DATETIME(시작) 원천.</summary>
    public string MissionDateFr { get; set; } = "";
    /// <summary>임무 종료 일자.</summary>
    public string MissionDateTo { get; set; } = "";
    /// <summary>임무 해역명.</summary>
    public string MissionSeaArea { get; set; } = "";
    /// <summary>임무 개요.</summary>
    public string MissionSummary { get; set; } = "";
    /// <summary>임무 관련 비고/특이사항.</summary>
    public string MissionComment { get; set; } = "";

    /// <summary>DetVesselClass → 신규 RECORDING_SYSTEM 코드 매핑.</summary>
    public string RecordingSystemMapped
    {
        get
        {
            var s = DetVesselClass.Trim().ToUpperInvariant();
            return s switch
            {
                "ISUS83-TCIS" or "ISUS83TCIS" or "ISUSTCIS" or "ISUS83" => "ISUS83-TCIS",
                "ISUS90" => "ISUS90",
                "JANGBOGO3" => "JANGBOGO3",
                "ADD" => "ADD",
                "US" or "USNAVY" => "US-NAVY",
                "" => "ETC",
                _ => "ETC"
            };
        }
    }
}
