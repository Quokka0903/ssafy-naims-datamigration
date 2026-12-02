using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.Models;

public sealed record FrameDuplicateChoice(string Action, string Label);
public sealed record FrameRootChoice(long SourcePk, string Label);

public sealed class FrameDuplicateRow : ObservableObject
{
    private string _action = "";
    private long? _canonical;
    public required FrameDuplicateCandidate Candidate { get; init; }
    public required int GroupNumber { get; init; }
    public required IReadOnlyList<FrameRootChoice> Roots { get; init; }
    public long SourcePk => Candidate.SourcePk;
    public long ParentSourcePk => Candidate.ParentSourcePk;
    public string ChangedAt => Candidate.ChangedAt?.ToString("yyyy-MM-dd HH:mm:ss.fffffff") ?? "(없음)";
    public long? DetectionCount => Candidate.DetectionCount;
    public string Comment => Candidate.Comment;
    public IReadOnlyList<FrameDuplicateChoice> Choices { get; } =
    [new("", "미결"), new(FrameDuplicateDecision.Separate, "별개 행으로 수용"), new(FrameDuplicateDecision.Duplicate, "대표 원본의 중복")];
    public string Action
    {
        get => _action;
        set
        {
            if (!SetProperty(ref _action, value ?? "")) return;
            if (_action != FrameDuplicateDecision.Duplicate) CanonicalSourcePk = null;
            OnPropertyChanged(nameof(NeedsCanonical));
        }
    }
    public bool NeedsCanonical => Action == FrameDuplicateDecision.Duplicate;
    public long? CanonicalSourcePk { get => _canonical; set => SetProperty(ref _canonical, value); }
}
