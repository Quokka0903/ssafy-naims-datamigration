namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>소스 상태 지문 — Trial 과 Commit 사이에 소스가 바뀌지 않았음을 확인한다.</summary>
public sealed class SourceFingerprint
{
    /// <summary>테이블 → "행수/최소PK/최대PK".</summary>
    public Dictionary<string, string> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime TakenAt { get; init; } = DateTime.Now;

    /// <summary>
    /// 두 지문으로 변경 여부를 판정할 수 있는지. 한쪽이라도 비어 있으면(소스 접속 실패 등으로 아무 표도 못 읽음)
    /// <see cref="Diff"/> 는 「차이 없음」을 돌려주지만 그것은 일치가 아니라 <b>측정 불능</b>이다.
    /// </summary>
    public static bool CanCompare(SourceFingerprint? trial, SourceFingerprint now) =>
        trial is { Tables.Count: > 0 } && now.Tables.Count > 0;

    /// <summary>비교할 수 없으면 그 사유(로그·중단 기록용 문구), 비교할 수 있으면 null.</summary>
    public static string? UnverifiableReason(SourceFingerprint? trial, SourceFingerprint now) =>
        CanCompare(trial, now)
            ? null
            : $"소스 지문을 채취하지 못했습니다(Trial 시점 {trial?.Tables.Count ?? 0}개 / 지금 {now.Tables.Count}개 테이블) — " +
              "Trial 이후 소스가 바뀌었는지 확인할 수 없습니다.";

    /// <summary>
    /// 커밋을 중단해야 할 이유 목록. 비교할 수 없으면 그 사유 한 줄, 비교할 수 있으면 <paramref name="trial"/> 과 달라진 표들.
    /// 비어 있으면 일치다.
    /// </summary>
    public static List<string> AbortReasons(SourceFingerprint? trial, SourceFingerprint now) =>
        UnverifiableReason(trial, now) is { } why ? new List<string> { why } : trial!.Diff(now);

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
