namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>
/// 협대역 탐지 1건. 표적의 협대역 음향 특성(축·기관 관련 주파수비, RPM 등)과
/// 분석 결과를 담음. SupplementNbDetectionInfo에 종속.
/// </summary>
public sealed class SupplementNbDetection
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>표적 번호(SupplementTarget.TargetNumber와 연결).</summary>
    public int TargetNumber { get; set; }
    /// <summary>탐지 시작 시각.</summary>
    public string DetTimeFr { get; set; } = "";
    /// <summary>탐지 종료 시각.</summary>
    public string DetTimeTo { get; set; } = "";
    /// <summary>진수(수록) 함정 함급.</summary>
    public string DetVesselClass { get; set; } = "";
    /// <summary>진수(수록) 함정명.</summary>
    public string DetVesselName { get; set; } = "";
    /// <summary>표적 식별 결과.</summary>
    public string TargetClassify { get; set; } = "";
    /// <summary>표적 거리.</summary>
    public double Distance { get; set; }
    /// <summary>표적 속력.</summary>
    public double Speed { get; set; }
    /// <summary>분석 결과 파일 경로/이름.</summary>
    public string AnalysisResultFile { get; set; } = "";

    /// <summary>특성 주파수(Hz).</summary>
    public double FeatureFreq { get; set; }
    /// <summary>우세(주요) 주파수(Hz).</summary>
    public double SuperiorFreq { get; set; }
    /// <summary>실린더 수.</summary>
    public int CylinderCount { get; set; }
    /// <summary>날개(Blade) 관련 주파수/비(BR).</summary>
    public double BR { get; set; }
    /// <summary>축 회전 관련 주파수/비(PSR).</summary>
    public double PSR { get; set; }
    /// <summary>축 회전수(PSRPM, RPM).</summary>
    public double PSRPM { get; set; }
    /// <summary>TSR 주파수/비.</summary>
    public double TSR { get; set; }
    /// <summary>CFR 주파수/비.</summary>
    public double CFR { get; set; }
    /// <summary>CSR 주파수/비.</summary>
    public double CSR { get; set; }
    /// <summary>기관(엔진) 관련 주파수/비(EFR).</summary>
    public double EFR { get; set; }
    /// <summary>기관 회전수(ERPM, RPM).</summary>
    public double ERPM { get; set; }
    /// <summary>관련 기계(소음원)명.</summary>
    public string Machine { get; set; } = "";
    /// <summary>SWATH 관련 값.</summary>
    public double SWATH { get; set; }
    /// <summary>특이 신호 여부/설명.</summary>
    public string OddSignal { get; set; } = "";
    /// <summary>LP 관련 값.</summary>
    public double LP { get; set; }
    /// <summary>피치(Pitch) 값.</summary>
    public double Pitch { get; set; }
    /// <summary>탐지 방위(좌/우현) 구분.</summary>
    public string DetSide { get; set; } = "";
    /// <summary>탐지 비고.</summary>
    public string Comment { get; set; } = "";

    /// <summary>협대역 지표(라인) 개수.</summary>
    public int IndexCount { get; set; }
    /// <summary>협대역 주파수 라인(지표) 목록.</summary>
    public List<SupplementNbIndex> Indices { get; } = new();
}
