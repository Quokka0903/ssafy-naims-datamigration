namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>멱등 충돌 결정 콤보의 항목.</summary>
public sealed class ConflictChoice
{
    public string Action { get; init; } = "";
    public string Label { get; init; } = "";
    public override string ToString() => Label;

    /// <summary>고를 수 있는 결정 전부(기본 = 유지).</summary>
    public static IReadOnlyList<ConflictChoice> All { get; } = new[]
    {
        new ConflictChoice { Action = DbToDbOptions.ConflictDecision.Keep,      Label = "유지 (기본)" },
        new ConflictChoice { Action = DbToDbOptions.ConflictDecision.Overwrite, Label = "덮어쓰기" },
        new ConflictChoice { Action = DbToDbOptions.ConflictDecision.NewValue,  Label = "새 값 입력" },
    };
}
