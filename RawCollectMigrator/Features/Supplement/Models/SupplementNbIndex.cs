namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>협대역 주파수 라인(지표) 1건. 중심 주파수·정규화 주파수·차수 등. SupplementNbDetection에 종속.</summary>
public sealed class SupplementNbIndex
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>표적 번호(SupplementNbDetection.TargetNumber와 연결).</summary>
    public int TargetNumber { get; set; }
    /// <summary>지표(라인) 순번.</summary>
    public int Index { get; set; }
    /// <summary>중심 주파수(Hz).</summary>
    public double CenterFreq { get; set; }
    /// <summary>정규화 주파수(Hz).</summary>
    public double NormalFreq { get; set; }
    /// <summary>하모닉(고조파) 차수.</summary>
    public int Harmonic { get; set; }
    /// <summary>소음원(발생원) 구분.</summary>
    public string NoiseSrc { get; set; } = "";
}
