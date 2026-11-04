using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>
/// 타겟 컬럼 값 변환 한 건 (JSON valueTransforms[]).
/// <para>
/// <b>멱등이 아니다</b> — plus1 을 두 번 걸면 +2 가 된다. 그래서 적용 지점은
/// 단 한 곳(<c>DbToDbExecutor.TransformMapped</c>)으로 묶어 두고 단위시험으로 보증한다.
/// </para>
/// </summary>
public sealed class RuleValueTransform
{
    public string Target { get; set; } = "";
    public string Column { get; set; } = "";
    /// <summary>"scale" · "map" · "plus1".</summary>
    public string Kind { get; set; } = "";
    public double Factor { get; set; } = 1.0;
    /// <summary>종전값(문자열) → 최종값.</summary>
    public Dictionary<string, long> Map { get; set; } = new();
    /// <summary>map 에서 나타나면 안 되는 종전값 — 조용히 넘기지 않고 드러낸다.</summary>
    public List<long> Forbid { get; set; } = new();
    /// <summary>map 에 없는 값을 그대로 통과시킬지(E20 MODE 처럼).</summary>
    public bool Passthrough { get; set; }
    public string Note { get; set; } = "";

    public string Key => $"{Target}.{Column}";
}
