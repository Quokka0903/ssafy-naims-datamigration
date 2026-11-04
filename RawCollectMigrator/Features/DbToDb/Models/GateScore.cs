using System.Text;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>한 게이트의 채점 결과.</summary>
public sealed class GateScore
{
    public string Name { get; init; } = "";
    public List<GateCheck> Checks { get; } = new();

    /// <summary>차단 항목이 하나도 불합격하지 않았는지.</summary>
    public bool Pass => Checks.All(c => c.Pass || !c.Blocking);
    public int Blocked => Checks.Count(c => !c.Pass && c.Blocking);
    public int Warnings => Checks.Count(c => !c.Pass && !c.Blocking);

    public void Add(string name, string value, string expected, bool pass, bool blocking, string detail = "")
        => Checks.Add(new GateCheck(name, value, expected, pass, blocking, detail));

    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"── {Name} ── {(Pass ? "통과" : "차단")} (차단 {Blocked} / 경고 {Warnings})");
        foreach (var c in Checks)
            sb.AppendLine($"  {c.Icon} {c.Name}: {c.Value}   (기준 {c.Expected})"
                        + (c.Detail.Length > 0 ? $"\n      ↳ {c.Detail}" : ""));
        return sb.ToString();
    }
}
