namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>같은 부모·특징값을 가진 원본 프레임. 동일 행이라는 판정은 포함하지 않는다.</summary>
public sealed record FrameDuplicateCandidate(
    string GroupKey, string Fingerprint, long SourcePk, long ParentSourcePk,
    DateTime? ChangedAt, long? DetectionCount, string Comment, IReadOnlyList<float?> Features, string Scope = "")
{
    public string Key => Scope.Length == 0 ? $"TR_FRAME|{SourcePk}" : $"TR_FRAME|{Scope}|{SourcePk}";
}

/// <summary>원본 프레임 후보에 대한 사용자 선택. 원본 내용이 바뀌면 다시 묻는다.</summary>
public sealed record FrameDuplicateDecision(string Action, string Fingerprint, long? CanonicalSourcePk = null)
{
    public const string Separate = "separate";
    public const string Duplicate = "duplicate";
}
