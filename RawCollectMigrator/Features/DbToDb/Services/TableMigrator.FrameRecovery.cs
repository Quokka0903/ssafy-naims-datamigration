using RawCollectMigrator.Features.DbToDb.Models;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

internal sealed partial class TableMigrator
{
    private async Task PrepareFrameIdentityRecoveryAsync(
        TableRun run, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        if (!run.Plan.SourceTable.Equals("TR_FRAME", StringComparison.OrdinalIgnoreCase)
            || run.SubtreeFk == null || !_opt.Writes) return;
        // 소스에서 공급하는 실제 저장값만 대조한다. 생성값/DEFAULT/IDENTITY는 근거로 쓰지 않는다.
        var columns = run.Insertable.Where(c => !c.HasDefault
            && !MigrationRules.IsHidden(run.Plan.TargetTable, c.Name)
            && (run.TargetToSource.ContainsKey(c.Name) || run.Plan.ForeignKeys.Any(f => f.TargetColumn.Equals(c.Name, StringComparison.OrdinalIgnoreCase))))
            .ToArray();
        if (columns.Length < 2) return;
        var candidates = run.Result.FrameDuplicateCandidates.ToDictionary(c => c.SourcePk);
        var expected = new List<ReusedRowMatcher.Row>();
        foreach (var row in rows)
        {
            var id = ToLong(row.GetValueOrDefault(run.Plan.SourcePk));
            // 같은 특징값 후보는 사용자 수용이 있을 때만 ID 복구를 시도한다.
            if (candidates.ContainsKey(id)
                && (!run.FrameDecisions.TryGetValue(id, out var choice) || choice.Action != FrameDuplicateDecision.Separate)) continue;
            try
            {
                var (names, values) = _svc.Values.BuildInsert(run.Plan, columns, run.TargetToSource, row, id);
                var stored = names.Select((name, i) => (name, value: values[i]))
                    .ToDictionary(x => x.name, x => x.value, StringComparer.OrdinalIgnoreCase);
                expected.Add(new(id, columns.Select(c => stored.GetValueOrDefault(c.Name)).ToArray()));
            }
            catch (RowSkip) { } // 저장할 수 없는 값에서 ID를 추측하지 않는다.
        }
        var actual = await _svc.Store.ReadFrameIdentityRowsAsync(run.Plan.TargetTable, columns, ct);
        run.RecoveredFrameIds = ReusedRowMatcher.Match(columns, expected, actual);
    }
}
