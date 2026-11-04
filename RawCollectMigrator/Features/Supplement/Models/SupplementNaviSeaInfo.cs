namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>세트(관측 회차)별 항해·해양환경 정보. 진수 위치·심도·속력과 수온 프로파일을 담음.</summary>
public sealed class SupplementNaviSeaInfo
{
    /// <summary>소속 세트 번호(SupplementSheet.SetCount 범위 내).</summary>
    public int SetIndex { get; set; }
    /// <summary>관측 일자.</summary>
    public string DetDate { get; set; } = "";
    /// <summary>관측 시각.</summary>
    public string DetTime { get; set; } = "";
    /// <summary>자함 심도(m).</summary>
    public int Depth { get; set; }
    /// <summary>예인배열(TA, Towed Array) 심도(m).</summary>
    public int TADepth { get; set; }
    /// <summary>위도.</summary>
    public double Latitude { get; set; }
    /// <summary>경도.</summary>
    public double Longitude { get; set; }
    /// <summary>진수 침로(항로).</summary>
    public string DetPath { get; set; } = "";
    /// <summary>자함 속력(kts).</summary>
    public double Speed { get; set; }
    /// <summary>해상 상황/기상.</summary>
    public string Situation { get; set; } = "";
    /// <summary>파고(m).</summary>
    public double WaveHeight { get; set; }
    /// <summary>해역 수심(m).</summary>
    public double RgnDepth { get; set; }

    /// <summary>수온 프로파일 측정점 개수.</summary>
    public int TemperatureCount { get; set; }
    /// <summary>심도별 수온·음속 프로파일 목록.</summary>
    public List<SupplementTemperature> Temperatures { get; } = new();
}
