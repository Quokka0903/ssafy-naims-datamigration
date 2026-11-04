using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>보조정보(로그시트) 적재 규약 (JSON supplement).</summary>
public sealed class RuleSupplement
{
    /// <summary>blob 코덱 선택자. 2009 = 로그시트/.alg 원본 바이트.</summary>
    public int DetSonar { get; set; } = 2009;
    /// <summary>해역 이름 → 코드(이미 1기반 — +1 하지 않는다).</summary>
    public Dictionary<string, int> SeaAreaFromName { get; set; } = new();
    public int SeaAreaDefault { get; set; }
}
