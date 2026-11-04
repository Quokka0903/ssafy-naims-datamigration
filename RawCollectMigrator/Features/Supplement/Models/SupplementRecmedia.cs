namespace RawCollectMigrator.Features.Supplement.Models;

/// <summary>수록매체 1건. 하나의 매체에 담긴 레코드(수록 구간) 집합을 표현.</summary>
public sealed class SupplementRecmedia
{
    /// <summary>매체 순번(0-base). 레코드의 RecmediaIndex와 연결.</summary>
    public int Index { get; set; }
    /// <summary>이 매체에 속한 레코드 개수.</summary>
    public int RecordCount { get; set; }
    /// <summary>매체에 담긴 수록 레코드 목록.</summary>
    public List<SupplementRecord> Records { get; } = new();
}
