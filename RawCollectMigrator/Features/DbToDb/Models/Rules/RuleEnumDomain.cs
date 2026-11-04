using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>
/// 규격 enum 한 열의 <b>값 영역</b> (JSON enumDomains[]).
///
/// <para>
/// <see cref="RuleValueTransform"/> 과 다르다 — 그쪽은 "종전값을 최종값으로 옮기는" 세대 전환이고,
/// 이쪽은 "이 열에 들어갈 수 있는 값은 이것뿐" 이라는 영역 정의다. 영역은 세대가 아니라 규격에서 온다.
/// </para>
/// </summary>
public sealed class RuleEnumDomain
{
    public string Target { get; set; } = "";
    public string Column { get; set; } = "";
    /// <summary>규격 E-코드(예: "E22").</summary>
    public string Spec { get; set; } = "";
    /// <summary>이 열에 적법한 값 전부.</summary>
    public List<long> Allowed { get; set; } = new();
    /// <summary>"모른다" 를 뜻하는 적법한 값. 값이 없거나 영역 밖 텍스트일 때 쓴다.</summary>
    public long Unknown { get; set; }
    /// <summary>영역 밖 값 → 적법한 값 (예: 0 → 4). 여기에도 없으면 드러낸다.</summary>
    public Dictionary<string, long> Map { get; set; } = new();
    /// <summary>레거시 텍스트 코드 → 값 (예: "AI" → 1).</summary>
    public Dictionary<string, long> FromText { get; set; } = new();
    public string Note { get; set; } = "";

    public string Key => $"{Target}.{Column}";
}
