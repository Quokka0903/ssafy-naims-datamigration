namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>
/// 표적(Contact) 1건. 수록 조건(소나·감도·전치증폭·AGC 등)과 표적 식별
/// (국적/종류/함급/함명)·기동 정보를 담음. SupplementTargetInfo에 종속.
/// </summary>
public sealed class SupplementTarget
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>표적 번호. 협대역 탐지(SupplementNbDetection.TargetNumber)와 연결.</summary>
    public int TargetNumber { get; set; }
    /// <summary>접촉(수록) 시작 시각.</summary>
    public string ContactRecTimeFr { get; set; } = "";
    /// <summary>접촉(수록) 종료 시각.</summary>
    public string ContactRecTimeTo { get; set; } = "";
    /// <summary>식별(분류) 방법.</summary>
    public string ClassifyMethod { get; set; } = "";
    /// <summary>탐지 소나.</summary>
    public string DetSonar { get; set; } = "";
    /// <summary>감도 설정.</summary>
    public string Sensitivity { get; set; } = "";
    /// <summary>전치증폭기(Preamplifier) 설정.</summary>
    public string Preamplifier { get; set; } = "";
    /// <summary>자동이득제어(AGC) 설정.</summary>
    public string AGC { get; set; } = "";
    /// <summary>수록매체 번호.</summary>
    public string RecmediaNumber { get; set; } = "";
    /// <summary>선미/선수(AFT/FWD) 구분.</summary>
    public string AFTFWD { get; set; } = "";
    /// <summary>추적 채널.</summary>
    public string TrackChannel { get; set; } = "";
    /// <summary>원신호(Raw signal) 번호.</summary>
    public string RawsignalNumber { get; set; } = "";
    /// <summary>원신호 파일/이름.</summary>
    public string RawsignalName { get; set; } = "";
    /// <summary>주파수 대역(Hz).</summary>
    public double FrequencyBand { get; set; }
    /// <summary>표본화율(sample rate, Hz).</summary>
    public double SampleRate { get; set; }
    /// <summary>표적 국적.</summary>
    public string Nation { get; set; } = "";
    /// <summary>표적 종류(수상함/잠수함 등).</summary>
    public string TargetType { get; set; } = "";
    /// <summary>표적 함급.</summary>
    public string TargetClass { get; set; } = "";
    /// <summary>표적 함명.</summary>
    public string TargetName { get; set; } = "";
    /// <summary>표적 기동 모드.</summary>
    public string NaviMode { get; set; } = "";
    /// <summary>표적 거리(m 또는 yd).</summary>
    public double TargetDistance { get; set; }
    /// <summary>표적 속력(kts).</summary>
    public double TargetSpeed { get; set; }
    /// <summary>기관(엔진) 형식.</summary>
    public string EngineType { get; set; } = "";
    /// <summary>탐지 신호 형식.</summary>
    public string DetsignalType { get; set; } = "";
}
