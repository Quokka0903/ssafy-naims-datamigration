namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>소스 상태 지문 — Trial 과 Commit 사이에 소스가 바뀌지 않았음을 확인한다.</summary>
public sealed class SourceFingerprint
{
    /// <summary>테이블 → "행수/최소PK/최대PK".</summary>
    public Dictionary<string, string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime TakenAt { get; init; } = DateTime.Now;

    /// <summary>다른 지문과 다른 테이블 목록을 돌려준다(같으면 빈 목록).</summary>
    public List<string> Diff(SourceFingerprint other)
    {
        var diff = new List<string>();
        foreach (var (k, v) in Tables)
        {
            if (!other.Tables.TryGetValue(k, out var w))
                diff.Add($"{k}: 이후 조회 실패");
            else if (v != w)
                diff.Add($"{k}: {v} → {w}");
        }
        foreach (var k in other.Tables.Keys.Where(k => !Tables.ContainsKey(k)))
            diff.Add($"{k}: 새로 나타남");
        return diff;
    }
}
