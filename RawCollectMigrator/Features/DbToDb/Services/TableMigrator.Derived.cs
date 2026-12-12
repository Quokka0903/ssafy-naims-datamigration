using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>산출 자식 행(소스에 없고 부모 행에서 만들어지는 행) 적재와 표 한 개의 실행 상태.</summary>
internal sealed partial class TableMigrator
{
    // [NAIMS-ISSUE:DERIVED-CHILD] [찾기:스펙트로그램]
    /// <summary>
    /// 부모 INSERT 직후, 소스에 대응이 없어 산출이 필요한 자식행을 넣는다.
    /// 현재 대상은 STD_AI_SNIPPET → STD_AI_SPECTROGRAM 뿐이다(스니펫 원음에서 스펙트로그램 생성).
    /// 산출에 실패하면 부모까지 되돌리지 않고 오류만 남긴다 — 스니펫 자체는 유효하기 때문.
    /// 다만 기준식별은 이 자식이 있어야 스니펫을 전시하므로, 실패는 반드시 결과에 드러낸다.
    /// </summary>
    private async Task InsertDerivedChildAsync(
        TablePlan plan, IReadOnlyDictionary<string, object?> row, long parentId,
        TableResult res, CancellationToken ct)
    {
        if (plan.DerivedChild is not { } spec || _snips == null || parentId <= 0) return;

        try
        {
            var vals = _snips.BuildAiSpectrogramRow(row, DateTime.Now);
            if (vals == null)
            {
                // [NAIMS-ISSUE:EMPTY-ON-MISSING] 참조 파일이 없어서 못 만든 것은 결함이 아니라
                //   이미 '빈 값 적재' 로 집계된 사건의 결과다. 같은 사건을 오류로 또 세면
                //   사람은 고칠 수 없는 항목을 붙들게 된다. 파일 부재가 원인이면 조용히 넘어간다
                //   (건수는 04/07_missing_files 목록에 소스 PK 까지 남아 있다).
                if (_snips.CurrentMissing.Count == 0 && res.Errors.Count < ErrorSampleLimit)
                    res.Errors.Add($"{spec.TargetTable}: 스펙트로그램 생성 불가(원음이 너무 짧음) — 부모 RECORD_ID={parentId}");
                return;
            }

            // 타겟에 실제 있는 컬럼만 넣는다(스키마 차이로 INSERT 가 깨지지 않게).
            var have = _tgt.Columns(spec.TargetTable)
                           .Select(c => c.Name)
                           .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (have.Count == 0)
            {
                if (res.Errors.Count < ErrorSampleLimit)
                    res.Errors.Add($"{spec.TargetTable}: 타겟 스키마 없음 — 스펙트로그램 자식행 생략");
                return;
            }

            var cols = new List<string> { spec.ParentFkColumn };
            var pars = new List<object?> { parentId };
            foreach (var (k, v) in vals)
                if (have.Contains(k)) { cols.Add(k); pars.Add(v); }

            await TargetRowStore.ExecInsertAsync(_tcn!, _tx, spec.TargetTable, cols, pars, ct);
            res.DerivedChildren++;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            res.DerivedChildFailures++;   // 표본 상한과 무관하게 센다 — 상한 뒤의 실패가 흔적 없이 사라지지 않게
            if (res.Errors.Count < ErrorSampleLimit)
                res.Errors.Add($"{spec.TargetTable} 자식행 실패(부모 RECORD_ID={parentId}): " +
                               ExceptionText.Describe(ex));
        }
    }

    /// <summary>테이블 한 개를 이관하는 동안의 상태(계획 · 결과 · 컬럼 대응 · 부모 스냅샷 · 경고 중복 방지).</summary>
    private sealed class TableRun
    {
        public TableRun(TablePlan plan, TableResult result, IReadOnlyList<string> dedupKeys,
                        Dictionary<string, string> targetToSource, List<TargetColumn> insertable)
        {
            Plan = plan;
            Result = result;
            DedupKeys = dedupKeys;
            TargetToSource = targetToSource;
            Insertable = insertable;
        }

        public TablePlan Plan { get; }
        public TableResult Result { get; }
        public IReadOnlyList<string> DedupKeys { get; }
        /// <summary>타겟컬럼 → 소스컬럼 (실매핑된 것만).</summary>
        public Dictionary<string, string> TargetToSource { get; }
        public List<TargetColumn> Insertable { get; }
        public Dictionary<long, FrameDuplicateDecision> FrameDecisions { get; } = new();
        public Dictionary<long, long> RecoveredFrameIds { get; set; } = new();
        public ForeignKeyLink? SubtreeFk { get; set; }
        /// <summary>타겟 부모 id → 기존 자식 수.</summary>
        public Dictionary<long, ChildStat>? TargetChildCount { get; set; }
        /// <summary>소스 부모 FK 값 → 소스 자식 수.</summary>
        public Dictionary<long, int>? SourceChildCount { get; set; }
        /// <summary>부분 누락 경고를 남긴 부모(중복 경고 방지).</summary>
        public HashSet<long> PartialWarned { get; } = new();
        public HashSet<string> UnresolvedParentWarned { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
