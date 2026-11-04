using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 테이블 한 개를 이관한다(<see cref="DbToDbExecutor"/> 에서 분리).
/// 계획 검증 → 소스→타겟 컬럼 대응 → 자연키 재사용 선점 → 소스 읽기 → 부모 단위 스냅샷 →
/// 행별 멱등 대조(재사용 · 부모 단위 · 복합 자연키 · 링크 튜플) → INSERT(+ 산출 자식행).
/// 실행 한 번 동안 <see cref="RunServices"/> 의 공유 연결 · 트랜잭션 · 매핑을 쓴다.
/// </summary>
    /// <summary>테이블당 보관하는 오류 표본 상한. 원인 파악에는 이 정도면 충분하다.</summary>
internal sealed class TableMigrator
{
    internal const int ErrorSampleLimit = 20;

    private readonly RunServices _svc;
    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly CryptoContext _crypto;
    private readonly IdRemapper _ids;
    private readonly TargetSchema _tgt;
    private readonly SnippetContentProvider? _snips;
    private readonly Dictionary<string, HashSet<long>>? _classScope;
    private readonly SqlConnection _tcn;
    private readonly SqlTransaction? _tx;

    /// <param name="svc">실행 한 번 동안의 공유 상태와 협력 객체.</param>
    internal TableMigrator(RunServices svc)
    {
        _svc = svc;
        _opt = svc.Options;
        _log = svc.Log;
        _crypto = svc.Crypto;
        _ids = svc.Ids;
        _tgt = svc.Target;
        _snips = svc.Snippets;
        _classScope = svc.ClassScope;
        _tcn = svc.Connection;
        _tx = svc.Transaction;
    }
    /// <summary>
    /// 테이블 한 개를 이관한다(비동기). 소스/타겟 컬럼 로드 → 플랜의 PK·FK 컬럼 존재 사전 검증 →
    /// 컬럼 매퍼로 소스→타겟 대응 → (정책 시) 자연키 재사용 선점 → 복호화 SELECT 로 소스 읽기 →
    /// CLASS 범위 필터 적용 → 행별로 멱등성 검사 후 INSERT 를 수행한다.
    /// 부작용: DryRun 은 음수 가상 RECORD_ID 를, Trial·Commit 은 실제 신규 RECORD_ID 를
    /// IdRemapper(_ids) 에 기록해 이후 자식 FK 치환이 이어지게 한다. res 에 집계/오류를 누적한다.
    /// 멱등성: ① 부모가 재사용(기존)이면 자식도 스킵(재사용 표시), ② 복합 자연키로 타겟에 이미 있으면 재사용.
    /// </summary>
    /// <param name="plan">이 테이블의 이관 규칙(소스·타겟·PK·FK·재사용/중복키 정책).</param>
    /// <param name="res">이 테이블의 결과 집계 객체(소스행/적재/재사용/건너뜀/오류를 갱신).</param>
    /// <param name="ct">취소 토큰(행 단위로 확인).</param>
    internal async Task MigrateTableAsync(TablePlan plan, TableResult res, CancellationToken ct)
    {
        _svc.SetCurrentResult(res);
        res.SourcePk = plan.SourcePk;
        var dedupKeys = ValidateDedupKeys(plan, res);
        var srcCols = await _svc.Source.LoadSourceColumnsAsync(plan.SourceTable, ct);
        var tgtCols = _tgt.Columns(plan.TargetTable);
        if (FindPlanError(plan, srcCols, tgtCols) is { } planError)
        {
            res.Errors.Add(planError);
            return;
        }

        var tgtToSrc = BuildTargetToSourceMap(plan, srcCols, tgtCols);

        // 재사용 정책: 소스(pk, 자연키) ↔ 타겟(자연키) 대조로 기존 RECORD_ID 선점
        if (plan.Reuse == ReusePolicy.ReuseByNaturalKey
            && !string.IsNullOrEmpty(plan.SourceKeyColumn) && !string.IsNullOrEmpty(plan.TargetKeyColumn))
        {
            await _svc.Source.SeedReuseAsync(plan, srcCols, ct);
        }

        var rows = await ReadTableRowsAsync(plan, res, srcCols, ct);

        // 숨김(삭제 예정) 컬럼도, 현재 스키마에 NOT NULL 로 남아 있으면 채워야 INSERT 가 된다.
        // (nullable/기본값 있는 숨김 컬럼은 TryResolve 에서 생략된다)
        var insertable = tgtCols.Where(c => c.IsInsertable).ToList();
        var run = new TableRun(plan, res, dedupKeys, tgtToSrc, insertable);
        await PrepareSubtreeSnapshotAsync(run, rows, ct);

        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (_opt.MaxRowsPerTable > 0 && (res.Inserted + res.Reused + res.Skipped) >= _opt.MaxRowsPerTable)
                break;
            await MigrateRowAsync(run, row, ct);
        }
    }

    /// <summary>
    /// 소스 · 타겟 컬럼과 계획이 맞는지 INSERT 전에 확인한다. 맞지 않으면 그 사유를, 맞으면 null.
    /// 플랜의 소스 PK/FK 컬럼명이 실제 소스 스키마에 없으면 row[컬럼]이 조용히 null → 0-sentinel 로
    /// 잘못 채워지므로, 삽입 전에 명확히 막는다.
    /// </summary>
    private static string? FindPlanError(
        TablePlan plan, IReadOnlyList<ColumnInfo> srcCols, IReadOnlyList<TargetColumn> tgtCols)
    {
        if (srcCols.Count == 0) return "소스 컬럼을 읽지 못함";
        if (tgtCols.Count == 0) return $"타겟 {plan.TargetTable} 스키마 없음";

        var srcNames = new HashSet<string>(srcCols.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        if (!srcNames.Contains(plan.SourcePk))
            return $"플랜 오류: 소스 PK 컬럼 '{plan.SourcePk}' 가 {plan.SourceTable} 에 없음 " +
                   $"(실제: {string.Join(", ", srcCols.Take(12).Select(c => c.Name))}…)";

        var missingFk = plan.ForeignKeys.FirstOrDefault(fk => !srcNames.Contains(fk.SourceColumn));
        return missingFk == null
            ? null
            : $"플랜 오류: FK 소스 컬럼 '{missingFk.SourceColumn}'(→{missingFk.ParentSourceTable}) 가 " +
              $"{plan.SourceTable} 에 없음 — 매핑 계획 수정 필요";
    }

    /// <summary>컬럼 매퍼로 소스→타겟 대응(동일/별칭/정규화 등)을 만들고, 실매핑된 타겟컬럼 → 소스컬럼 사전을 돌려준다.</summary>
    private static Dictionary<string, string> BuildTargetToSourceMap(
        TablePlan plan, IReadOnlyList<ColumnInfo> srcCols, IReadOnlyList<TargetColumn> tgtCols)
    {
        var tgtAsInfo = tgtCols.Select((c, i) => new ColumnInfo
        { Name = c.Name, DataType = c.DataType, MaxLength = c.MaxLength, Ordinal = i }).ToList();
        var mappings = ColumnMapper.Build(srcCols, tgtAsInfo, plan.SourceTable, plan.TargetTable);
        return mappings
            .Where(m => m.Status is MappingStatus.Exact or MappingStatus.Renamed
                        && !string.IsNullOrEmpty(m.SourceName) && !string.IsNullOrEmpty(m.TargetName))
            .GroupBy(m => m.TargetName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().SourceName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>소스 행을 복호화 SELECT 로 읽고 CLASS 범위 필터를 적용한다. res.SourceRows 를 채운다.</summary>
    private async Task<List<Dictionary<string, object?>>> ReadTableRowsAsync(
        TablePlan plan, TableResult res, IReadOnlyList<ColumnInfo> srcCols, CancellationToken ct)
    {
        var kind = _opt.SourceKind;
        // 소스 읽기 (복호화 SELECT)
        await using var scn = DbProvider.CreateConnection(kind, _opt.SourceMode, _opt.SourceConnStr);
        await scn.OpenAsync(ct);
        bool decrypt = _svc.Source.NeedsDecryption(plan);
        if (decrypt) await _crypto.OpenKeyAsync(scn, ct);

        var rows = await _svc.Source.ReadSourceRowsAsync(scn, kind, plan.SourceTable, srcCols, ct);
        if (decrypt) await _crypto.CloseKeyAsync(scn, ct);
        res.SourceRows = rows.Count;

        // CLASS 범위 필터: 허용 소스 PK 만 남긴다 (서브트리+참조 밖 행 제거)
        if (_classScope != null && _classScope.TryGetValue(plan.SourceTable, out var allowedPks))
        {
            int before = rows.Count;
            rows = rows.Where(r => allowedPks.Contains(ToLong(r.GetValueOrDefault(plan.SourcePk)))).ToList();
            res.SourceRows = rows.Count;
            if (before != rows.Count) _log($"    CLASS 필터: {before} → {rows.Count}행");
        }
        return rows;
    }

    /// <summary>
    /// 부모 단위 멱등: 부모별 "타겟 기존 자식 수 / 소스 자식 수" 를 실행 전에 한 번 읽는다.
    ///   (WasReused 가정 대신 실제 타겟 상태로 판정 — 자식을 지우고 재이관하면 다시 채워진다.)
    /// [NAIMS-ISSUE:PARTIAL-SKIP-LOSS] 부분 실패 자식 영구 누락 방지
    ///   · 복합키 dedup(②)이 있는 테이블은 ②가 행 단위라 누락 없이 멱등이 유지되므로
    ///     부모 단위 스킵(①)을 아예 쓰지 않는다. ①은 "부모에 자식이 1건이라도 있으면
    ///     전부 이관됨"으로 뭉뚱그려 판정해, 일부 행이 오류로 빠진 채 커밋되면
    ///     재실행에서 그 행들이 영구 누락된다.
    ///   · dedup 키가 없는 테이블은 부모별 자식 수를 소스와 비교해, 타겟이 부족하면
    ///     (행 식별 불가 → 스킵은 유지하되) 경고를 남겨 침묵을 없앤다.
    /// </summary>
    private async Task PrepareSubtreeSnapshotAsync(
        TableRun run, List<Dictionary<string, object?>> rows, CancellationToken ct)
    {
        var plan = run.Plan;
        if (plan.SubtreeParentColumn.Length == 0 || run.DedupKeys.Count > 0 || !_opt.Writes) return;

        var subtreeFk = plan.ForeignKeys.FirstOrDefault(f =>
            f.SourceColumn.Equals(plan.SubtreeParentColumn, StringComparison.OrdinalIgnoreCase));
        if (subtreeFk == null) return;

        run.SubtreeFk = subtreeFk;
        run.TargetChildCount = await _svc.Store.LoadParentChildCountsAsync(plan.TargetTable, subtreeFk.TargetColumn, ct);
        run.SourceChildCount = rows
            .GroupBy(r => ToLong(r.GetValueOrDefault(subtreeFk.SourceColumn)))
            .ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>
    /// 소스 한 행을 이관한다. 멱등 대조(재사용 → 부모 단위 → 복합 자연키 → 링크 튜플)를 차례로 보고,
    /// 어느 것에도 걸리지 않으면 INSERT 한다.
    /// </summary>
    private async Task MigrateRowAsync(TableRun run, Dictionary<string, object?> row, CancellationToken ct)
    {
        var plan = run.Plan;
        long srcPk = ToLong(row.GetValueOrDefault(plan.SourcePk));

        // 강제 재삽입 대상이면 멱등 검사를 모두 건너뛰고 항상 INSERT (삭제 후 재구축용).
        // 재구축 모드에서는 타겟을 이미 비웠으므로 멱등 대조가 무의미하다(그리고 위험하다 —
        // 같은 실행에서 방금 넣은 형제를 '기존'으로 오인할 수 있다). 전 테이블을 force 로 둔다.
        bool force = _opt.RebuildTargets || _opt.ForceReimportTables.Contains(plan.SourceTable);
        if (!force)
        {
            if (TryReuseMapped(run, srcPk)) return;
            if (TrySkipExistingSubtree(run, row, srcPk)) return;
            if (await TryReuseByCompositeKeyAsync(run, row, srcPk, ct)) return;
            if (await TrySkipExistingLinkAsync(run, row, srcPk, ct)) return;
        }

        await InsertRowAsync(run, row, srcPk, ct);
    }

    /// <summary>재사용: 자연키 선점으로 이미 매핑돼 있으면 INSERT 생략.</summary>
    private bool TryReuseMapped(TableRun run, long srcPk)
    {
        if (run.Plan.Reuse != ReusePolicy.ReuseByNaturalKey || !_ids.TryGet(run.Plan.SourceTable, srcPk, out var reusedId))
            return false;

        var res = run.Result;
        if (reusedId > 0) res.IdPairs.Add((srcPk, reusedId));
        res.ReusedSourcePks.Add(srcPk);
        res.Reused++;
        return true;
    }

    /// <summary>
    /// 멱등 ①(부모 단위): 타겟에 이미 이 부모의 자식이 있으면(=이미 이관됨) 스킵.
    ///   실행 전 스냅샷(TargetChildCount)으로 판정하므로, 같은 실행에서 새로 넣는 형제는 영향 없음.
    ///   자식을 지우고 재이관하면 부모 자식이 0 → 다시 채워진다. 손자도 이어서 스킵되게 표시.
    /// </summary>
    private bool TrySkipExistingSubtree(TableRun run, Dictionary<string, object?> row, long srcPk)
    {
        if (run.SubtreeFk is not { } subtreeFk || run.TargetChildCount is not { } tgtChildCount) return false;

        var parentSrcFk = row.GetValueOrDefault(subtreeFk.SourceColumn);
        var parentTid = _ids.Translate(subtreeFk.ParentSourceTable, parentSrcFk);
        if (parentTid is not { } ptid || !tgtChildCount.TryGetValue(ptid, out var stat) || stat.Count <= 0)
            return false;

        long have = stat.Count;
        long srcParentKey = ToLong(parentSrcFk);
        int want = run.SourceChildCount != null && run.SourceChildCount.TryGetValue(srcParentKey, out var w) ? w : 0;
        WarnPartialSubtree(run, subtreeFk, ptid, srcParentKey, have, want);
        MarkSubtreeChildReused(run, srcPk, stat, have, want);
        return true;
    }

    /// <summary>
    /// [NAIMS-ISSUE:PARTIAL-SKIP-LOSS] 타겟 자식 수가 소스보다 적으면 부분 누락이다.
    ///   행 식별 키가 없어 어느 행이 빠졌는지 특정할 수 없으므로 스킵은 유지하되,
    ///   침묵하지 않도록 부모당 1회 경고를 남겨 ForceReimport 재구축을 판단하게 한다.
    /// </summary>
    private void WarnPartialSubtree(TableRun run, ForeignKeyLink subtreeFk, long ptid, long srcParentKey, long have, int want)
    {
        if (have >= want || !run.PartialWarned.Add(ptid)) return;

        var res = run.Result;
        var msg = $"부모 {subtreeFk.ParentSourceTable}#{srcParentKey}: 타겟 자식 {have}건 / 소스 {want}건 " +
                  "— 부분 누락 의심. 해당 서브트리를 지우고 ForceReimport 로 재구축 필요.";
        res.PartialSkipWarnings++;
        if (res.Errors.Count < ErrorSampleLimit) res.Errors.Add(msg);
        _log("      ! " + msg);
    }

    /// <summary>
    /// 부모 단위 스킵한 행을 재사용으로 기록한다.
    /// [NAIMS-ISSUE:REUSED-PARENT-NO-ID] 이 경로는 "이미 있으니 넘어간다" 만 하고
    ///   타겟 RECORD_ID 를 남기지 않았다. 그러면 이 행을 부모로 삼는 자식이 재실행에서
    ///   전부 FK 미해결로 빠진다(실측: HARMONICS 56건, SIG_SNIPPET 22건 전량 유실).
    ///   부모 밑에 소스도 타겟도 자식이 정확히 1건이면 그 짝은 추정이 아니라 확정이므로
    ///   여기서 ID 를 되찾아 등록한다. 2건 이상이면 어느 것이 어느 것인지 알 수 없어
    ///   등록하지 않고, 자식 쪽에서 'FK-부모ID미상' 으로 정확히 드러낸다.
    /// </summary>
    private void MarkSubtreeChildReused(TableRun run, long srcPk, ChildStat stat, long have, int want)
    {
        var plan = run.Plan;
        var res = run.Result;
        long? recovered = (have == 1 && want == 1 && stat.OnlyId > 0) ? stat.OnlyId : null;
        if (recovered is { } rid)
        {
            _ids.MarkReused(plan.SourceTable, srcPk, rid);
            res.IdPairs.Add((srcPk, rid));
        }
        else
        {
            _ids.MarkReused(plan.SourceTable, srcPk);
            if (plan.DedupKeyColumns.Count == 0 && string.IsNullOrEmpty(plan.TargetKeyColumn)
                && run.UnresolvedParentWarned.Add(plan.SourceTable))
            {
                var msg = $"{plan.SourceTable}: 부모단위 스킵으로 재사용했으나 식별 키가 없어 " +
                          "타겟 RECORD_ID 를 되찾을 수 없습니다 — 이 테이블을 부모로 삼는 자식은 " +
                          "이번 실행에서 이관되지 않습니다(FK-부모ID미상). " +
                          "MigrationPlan 에 DedupKeyColumns 를 지정하거나 ForceReimport 로 재구축하세요.";
                res.Errors.Add(msg);
                _log("      ! " + msg);
            }
        }
        res.ReusedSourcePks.Add(srcPk);
        res.Reused++;
    }

    /// <summary>멱등 ②(복합 자연키): (부모 FK + 키 컬럼)로 타겟에 이미 있으면 재사용.</summary>
    private async Task<bool> TryReuseByCompositeKeyAsync(
        TableRun run, Dictionary<string, object?> row, long srcPk, CancellationToken ct)
    {
        if (run.DedupKeys.Count == 0 || _opt.IsDryRun) return false;

        var plan = run.Plan;
        var res = run.Result;
        var existingId = await _svc.Store.FindExistingByCompositeKeyAsync(plan, run.DedupKeys, run.TargetToSource, row, srcPk, ct);
        if (existingId is not { } eid) return false;

        // [찾기:충돌해결] 타겟에 부합하는 행이 이미 있다. 사람이 정해 둔 것이 있으면 그대로 한다.
        var decision = _svc.Conflicts.ConflictFor(plan.SourceTable, srcPk);
        if (eid > 0 && decision != null && decision.Action != DbToDbOptions.ConflictDecision.Keep)
        {
            if (await _svc.Conflicts.OverwriteAsync(plan, run.Insertable, run.TargetToSource, row, srcPk, eid, decision, res, ct))
            {
                _ids.MarkReused(plan.SourceTable, srcPk, eid);
                res.IdPairs.Add((srcPk, eid));
                res.Overwritten++;
                return true;
            }
        }
        else if (eid > 0)
        {
            // 정해 둔 것이 없으면 종전대로 <유지>하되, 무엇이 달라지는지는 남긴다.
            // 그래야 리허설을 보고 실제 이관 전에 정할 수 있다.
            await _svc.Conflicts.NoteConflictAsync(plan, run.Insertable, run.TargetToSource, row, srcPk, eid, res, ct);
        }

        _ids.MarkReused(plan.SourceTable, srcPk, eid);
        if (eid > 0) res.IdPairs.Add((srcPk, eid));
        res.ReusedSourcePks.Add(srcPk);
        res.Reused++;
        return true;
    }

    /// <summary>
    /// 멱등 ③(링크 튜플): 링크 테이블은 모든 FK 값 조합으로 대조 — 관계는 항상 채운다.
    ///   같은 FK 조합이 이미 있으면 스킵, 없으면 INSERT 로 관계 생성.
    /// </summary>
    private async Task<bool> TrySkipExistingLinkAsync(
        TableRun run, Dictionary<string, object?> row, long srcPk, CancellationToken ct)
    {
        if (!run.Plan.DedupByForeignKeys || _opt.IsDryRun) return false;
        if (!await _svc.Store.LinkExistsAsync(run.Plan, row, ct)) return false;

        _ids.MarkReused(run.Plan.SourceTable, srcPk);
        run.Result.ReusedSourcePks.Add(srcPk);
        run.Result.Reused++;
        return true;
    }

    /// <summary>
    /// 한 행의 값을 산출해 INSERT 한다(DryRun 은 음수 가상 RECORD_ID 만 배정).
    /// 값을 정할 수 없거나 실패하면 건너뜀으로 세고 사유를 분류해 남긴다.
    /// </summary>
    private async Task InsertRowAsync(TableRun run, Dictionary<string, object?> row, long srcPk, CancellationToken ct)
    {
        var plan = run.Plan;
        var res = run.Result;
        try
        {
            var (cols, vals) = _svc.Values.BuildInsert(plan, run.Insertable, run.TargetToSource, row, srcPk);
            if (cols.Count == 0)
            {
                res.Skipped++;
                return;
            }

            // 값 산출이 끝난 지금이 "이 행이 어떤 파일을 못 찾았는지" 를 아는 유일한 시점이다.
            if (_snips is { } sp && sp.CurrentMissing.Count > 0)
                foreach (var (missKind, missFile) in sp.CurrentMissing)
                    res.MissingFileRefs.Add((srcPk, missKind, missFile));

            if (_opt.IsDryRun)
            {
                // 계획만: 새 RECORD_ID 를 음수 가상값으로 배정해 자식 FK 치환이 이어지게 함
                _ids.Add(plan.SourceTable, srcPk, -(res.Inserted + 1));
                res.Inserted++;
            }
            else
            {
                // Trial·Commit: 공유 연결·트랜잭션으로 실제 INSERT (Trial 은 마지막에 롤백)
                long newId = await TargetRowStore.ExecInsertAsync(_tcn!, _tx, plan.TargetTable, cols, vals, ct);
                _ids.Add(plan.SourceTable, srcPk, newId);
                if (newId > 0) res.IdPairs.Add((srcPk, newId));
                res.Inserted++;

                // [NAIMS-ISSUE:DERIVED-CHILD] 소스에 없어 산출해야 하는 자식행(AI 스펙트로그램)
                await InsertDerivedChildAsync(plan, row, newId, res, ct);
            }
        }
        catch (RowSkip rs)
        {
            res.Skipped++;
            res.AddSkipReason(rs.Category);   // [NAIMS-ISSUE:GATE-METRICS] 게이트 채점 근거
            if (res.Errors.Count < ErrorSampleLimit) res.Errors.Add($"행 PK={srcPk} 스킵: {rs.Message}");
        }
        catch (Exception ex)
        {
            res.Skipped++;
            res.AddSkipReason(SkipKindOf(ex));
            if (res.Errors.Count < ErrorSampleLimit) res.Errors.Add($"행 PK={srcPk}: {ExceptionText.Describe(ex)}");
        }
    }

    /// <summary>
    /// 행 실패 예외의 스킵 사유 분류.
    /// [NAIMS-ISSUE:MISSING-FILE] 참조 파일 부재는 '예외' 로 뭉뚱그리면 안 된다.
    ///   원인이 코드가 아니라 자료이고, 조치도 다르다(파일을 구해 오는 것).
    ///   게이트가 이 둘을 같은 무게로 다루면 파일 몇 건 때문에 이관 전체가 막힌다.
    /// [찾기:파일부재해결] 사람이 '버림' 으로 정한 것은 사고가 아니라 결정이다 —
    ///   파일부재(고칠 것)·예외(도구 결함)와 같은 칸에 세면 판단이 흐려진다.
    /// </summary>
    private static string SkipKindOf(Exception ex) =>
        ex is SnippetContentProvider.ManualFileDiscardException ? SkipKind.ManualDiscard
        : ex is System.IO.IOException ? SkipKind.MissingFile : SkipKind.Exception;

    // [NAIMS-ISSUE:DEDUP-KEY-VALIDATE] 계획의 dedup 키를 실제 타겟 스키마와 대조
    /// <summary>
    /// 계획에 적힌 DedupKeyColumns 중 실제 타겟 테이블에 존재하는 것만 남긴다.
    ///
    /// 키 컬럼명은 현장 스키마 실측 없이 확정할 수 없는 것이 있어, 일부만 맞으면
    /// "부분 키"로 과도하게 재사용(서로 다른 행을 같은 행으로 오인)할 위험이 있다.
    /// 그래서 하나라도 어긋나면 그 테이블의 복합키 멱등을 통째로 끄고,
    /// 대신 "재실행 시 중복 위험"을 결과·로그에 분명히 남긴다(침묵 금지).
    /// </summary>
    private IReadOnlyList<string> ValidateDedupKeys(TablePlan plan, TableResult res)
    {
        if (plan.DedupKeyColumns.Count == 0) return Array.Empty<string>();

        var have = _tgt.Columns(plan.TargetTable)
                       .Select(c => c.Name)
                       .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = plan.DedupKeyColumns.Where(k => !have.Contains(k)).ToList();
        if (missing.Count == 0) return plan.DedupKeyColumns;

        var msg = $"dedup 키 컬럼 없음({string.Join(", ", missing)}) → {plan.TargetTable} 복합키 멱등 비활성. " +
                  "⚠ 재실행 시 중복 INSERT 위험 — 타겟 스키마 확인 후 MigrationPlan 의 DedupKeyColumns 를 교정하세요.";
        res.DedupDisabledColumns += missing.Count;
        res.Errors.Add(msg);
        _log("    ! " + msg);
        return Array.Empty<string>();
    }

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
