using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>파일 부재 해결 대상 파일 하나.</summary>
public sealed class MissingFileRow : ObservableObject
{
    private string _action = DbToDbOptions.MissingFileDecision.Empty;
    private string _substitutePath = "";

    public string Kind { get; init; } = "";
    public string FileName { get; init; } = "";

    /// <summary>이 파일을 참조하는 (소스표, PK) 목록 — 사람이 무게를 가늠할 근거.</summary>
    public List<(string Table, long Pk)> Refs { get; } = new();

    public string RefText => Refs.Count == 0
        ? ""
        : Refs.Count <= 3
            ? string.Join(", ", Refs.Select(r => $"{r.Table}#{r.Pk}"))
            : $"{Refs[0].Table}#{Refs[0].Pk} 외 {Refs.Count - 1}건";

    public IReadOnlyList<MissingFileChoice> Choices => MissingFileChoice.All;

    public string Action
    {
        get => _action;
        set
        {
            if (!SetProperty(ref _action, value)) return;
            // '다른 파일 지정' 을 풀면 경로도 함께 지운다 —
            // 안 쓰는 경로가 남아 있으면 나중에 무엇이 유효한지 알 수 없다.
            if (value != DbToDbOptions.MissingFileDecision.Substitute) SubstitutePath = "";
        }
    }

    public string SubstitutePath
    {
        get => _substitutePath;
        set => SetProperty(ref _substitutePath, value ?? "");
    }
}
