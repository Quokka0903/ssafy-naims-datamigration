using RawCollectMigrator.Features.DbToDb.Models;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

internal sealed partial class TableMigrator
{
    /// <summary>
    /// 「부모 단위 스킵」으로 재사용된 행의 타겟 RECORD_ID 를 저장값 대조로 되찾는 표.
    /// 단일 자연키가 없어 dedup 키를 쓸 수 없는 표들이다 — TR_FRAME(특징값만 있음)과, 함정 아래 여러 행이 있는
    /// SIGNATURES · CHARACTERISTICS · IMAGE_DATA. 이 표들은 부모 아래 자식이 소스·타겟 1건씩일 때만 ID 가 복구돼
    /// (<see cref="MarkSubtreeChildReused"/>) 나머지 행의 자식(HARMONICS · SIG_SNIPPET 등)이 FK-부모ID미상으로 빠졌다.
    /// <para>dedup 키(복합키 대조)로 풀지 않는 까닭: 소스에 내용이 같은 행이 둘 있으면(SIGNATURES 100000004·100000005)
    /// 키가 그 둘을 한 행으로 뭉개 첫 적재에서 행이 조용히 사라진다. 여기서는 INSERT 여부를 바꾸지 않고
    /// 이미 재사용으로 판정된 행의 ID 만 되찾으며, 저장값이 소스·타겟 양쪽에서 각각 한 행에만 해당할 때만 연결한다
    /// (<see cref="ReusedRowMatcher"/>) — 구분 못 하는 행은 종전처럼 드러난다.</para>
    /// </summary>
    internal static bool UsesIdentityRecovery(string sourceTable) =>
        sourceTable.ToUpperInvariant() is "TR_FRAME" or "SIGNATURES" or "CHARACTERISTICS" or "IMAGE_DATA";

    private async Task PrepareFrameIdentityRecoveryAsync(
        TableRun run, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        if (!UsesIdentityRecovery(run.Plan.SourceTable)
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
