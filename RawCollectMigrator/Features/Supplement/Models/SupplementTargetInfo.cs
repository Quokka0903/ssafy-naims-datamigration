namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>세트별 표적 정보. 관측된 표적(Contact) 목록을 담음.</summary>
public sealed class SupplementTargetInfo
{
    /// <summary>소속 세트 번호.</summary>
    public int SetIndex { get; set; }
    /// <summary>표적 개수.</summary>
    public int TargetCount { get; set; }
    /// <summary>표적 목록.</summary>
    public List<SupplementTarget> Targets { get; } = new();
}
