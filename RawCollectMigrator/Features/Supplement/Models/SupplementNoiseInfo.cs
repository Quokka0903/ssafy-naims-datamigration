namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>세트별 소음원 정보. 관측 중 가동된 자함 기계류 소음 목록을 담음.</summary>
public sealed class SupplementNoiseInfo
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>기계(소음원) 개수.</summary>
    public int MachineCount { get; set; }
    /// <summary>소음원 기계 목록.</summary>
    public List<SupplementMachine> Machines { get; } = new();
}
