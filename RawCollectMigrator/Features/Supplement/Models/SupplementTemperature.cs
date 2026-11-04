namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>수온 프로파일 측정점 1건(심도별 수온·음속·염도). SupplementNaviSeaInfo에 종속.</summary>
public sealed class SupplementTemperature
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>측정점 순번.</summary>
    public int Index { get; set; }
    /// <summary>측정 심도(m).</summary>
    public double Depth { get; set; }
    /// <summary>수온(℃).</summary>
    public double Temperature { get; set; }
    /// <summary>음속(m/s).</summary>
    public double Sonic { get; set; }
    /// <summary>염분(psu).</summary>
    public double Salt { get; set; }
    /// <summary>수온약층(층심도) 심도(m).</summary>
    public double GradeDepth { get; set; }
    /// <summary>측정점 비고.</summary>
    public string Comment { get; set; } = "";
}
