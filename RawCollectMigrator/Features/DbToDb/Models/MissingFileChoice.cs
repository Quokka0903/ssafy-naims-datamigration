namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>파일 부재 해결 결정 콤보의 항목.</summary>
public sealed class MissingFileChoice
{
    public string Action { get; init; } = "";
    public string Label { get; init; } = "";
    public override string ToString() => Label;

    /// <summary>고를 수 있는 결정 전부(기본 = 빈 값으로 적재).</summary>
    public static IReadOnlyList<MissingFileChoice> All { get; } = new[]
    {
        new MissingFileChoice { Action = DbToDbOptions.MissingFileDecision.Empty,      Label = "빈 값으로 적재 (기본)" },
        new MissingFileChoice { Action = DbToDbOptions.MissingFileDecision.Discard,    Label = "행 버림" },
        new MissingFileChoice { Action = DbToDbOptions.MissingFileDecision.Substitute, Label = "다른 파일 지정" },
    };
}
