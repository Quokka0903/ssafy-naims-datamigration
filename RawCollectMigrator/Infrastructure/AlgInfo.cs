namespace RawCollectMigrator.Infrastructure;

/// <summary>
/// 보조정보.alg 파서. 레거시 AAS 'LOGSHT' 포맷 (UtilFileManage::ReadLogshtFile 기준).
/// 파일 시작 부분: 임무정보 헤더 — 고정폭 EUC-KR 텍스트.
///   offset 0..29   szDetPlatform        (30 bytes) - 진수체계 (탐지플랫폼)
///   offset 30..49  szDetVesselClass     (20 bytes) - 진수계급 (체계명) → RECORDING_SYSTEM 매핑 키
///   offset 50..69  szDetVesselName      (20 bytes) - 진수함정 (함정명) → RECORDING_VESSEL
///   offset 70..77  szMissionDatefr      (8 bytes, YYYYMMDD) → RECORDING_DATETIME
///   offset 78..85  szMissionDateto      (8 bytes, YYYYMMDD)
///   offset 86..105 szMissionSeaArea     (20 bytes) - 임무해역
///   offset 106..185 szMissionSummary    (80 bytes)
///   offset 186..265 szMissionComment    (80 bytes)
///
/// ※ 한글은 EUC-KR(CP949)로 인코딩되어 있음.
/// </summary>
public sealed class AlgInfo
{
    public string DetPlatform { get; init; } = "";
    public string DetVesselClass { get; init; } = "";    // 진수 계급 → RECORDING_SYSTEM
    public string DetVesselName { get; init; } = "";     // 진수 함정명 → RECORDING_VESSEL
    public string MissionDateFrom { get; init; } = "";   // YYYYMMDD → RECORDING_DATETIME
    public string MissionDateTo { get; init; } = "";
    public string MissionSeaArea { get; init; } = "";
    public string MissionSummary { get; init; } = "";
    public string MissionComment { get; init; } = "";

    /// <summary>RECORDING_DATETIME 후보. MissionDateFrom 파싱.</summary>
    public DateTime? RecordingDateTime
    {
        get
        {
            if (MissionDateFrom.Length != 8) return null;
            if (!int.TryParse(MissionDateFrom.Substring(0, 4), out int y)) return null;
            if (!int.TryParse(MissionDateFrom.Substring(4, 2), out int mo)) return null;
            if (!int.TryParse(MissionDateFrom.Substring(6, 2), out int d)) return null;
            try { return new DateTime(y, mo, d); } catch { return null; }
        }
    }

    /// <summary>
    /// szDetVesselClass → RECORDING_SYSTEM 매핑.
    /// 레거시 AAS::ModelRawData::UpdateRawDMFfromLogsht(ModelRawData.cpp:2651) 기준 —
    /// AAS 가 만든 자료에서는 이 필드에 <b>체계명</b>이 들어 있어 그대로 매핑이 성립한다.
    ///
    /// ※ CDMU(USPASK) 가 만든 자료에서는 이 필드가 진짜 <b>함정급</b>("214") 이거나 시험 오염값
    ///   ("aaa"/"test"/"OT_옥포")이라 전부 ETC 로 떨어진다. 그런 자료의 수집체계는 자료관리파일.DMF
    ///   [LIST]수집체계 에만 있으므로 호출부가 DMF 를 우선 쓴다
    ///   (ExtractMigrationExecutor 의 [NAIMS-ISSUE:DMF-METADATA] 참조).
    /// </summary>
    public string RecordingSystemMapped => RecordingSystem.Normalize(DetVesselClass);
}
