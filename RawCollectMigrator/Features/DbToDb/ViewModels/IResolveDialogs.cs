using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>
/// 리허설 결과에서 사람이 정할 것을 묻는 하위 창(고아 · 파일 부재 · 멱등 충돌)을 띄우는 창구.
/// ViewModel 은 창을 직접 만들지 않는다. 결과는 저장된 결정이고, 취소하면 null.
/// </summary>
public interface IResolveDialogs
{
    Dictionary<string, long>? ResolveOrphans(MigrationReport report, DbToDbOptions opt);

    IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision>? ResolveMissingFiles(MigrationReport report);

    IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision>? ResolveConflicts(MigrationReport report);

    IReadOnlyDictionary<string, FrameDuplicateDecision>? ResolveFrameDuplicates(MigrationReport report);
}
