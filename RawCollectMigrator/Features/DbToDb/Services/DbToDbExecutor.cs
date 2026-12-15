using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

// ════════════════════════════════════════════════════════════════════════════
//  [가이드:이관흐름] [가이드:테이블매핑] [GUIDE:MIGRATION-FLOW] [GUIDE:TABLE-MAPPING] [찾기:이관실행] [찾기:INSERT]
//  ▣ 이 파일 = DB→DB 이관 엔진. 이관이 "어떻게 도는지"는 RunAsync() 부터 읽으면 된다.
//    실행 큰 흐름(RunAsync):
//     1) 타겟(NAIMS2) 연결·트랜잭션 열기 + TargetSchema.LoadAsync (타겟 스키마 파악)
//     2) CryptoContext.ProbeAsync — 소스 이름컬럼 복호 능력 판정  ([가이드:복호화] 참조)
//     3) 매핑규칙(mapping_rules.json → MigrationRules) 을 FK 위상정렬 순서로 순회
//     4) 테이블별 MigrateTableAsync():
//          SourceTableReader.ReadSourceRowsAsync (SELECT + 복호식)
//          → 행별 멱등 대조(재사용 · 부모단위 스킵 · 복합키 · 링크)
//          → InsertValueBuilder.BuildInsert: 형변환·기본값·COMMENT말머리·단위변환·FK치환(IdRemapper)
//          → TargetRowStore.ExecInsertAsync ("INSERT INTO [tgt](...) OUTPUT INSERTED.RECORD_ID VALUES(...)")
//          → 새 RECORD_ID 를 IdRemapper 에 기록 (스니펫 blob 은 파일 로드+그램 변환으로 채움)
//     5) 모드(RunMode): DryRun=계획만(미실행) / Trial=INSERT후 롤백 / Commit=실제 커밋
//    · 매핑 규칙 원본 : Features/DbToDb/mapping_rules.json   ([찾기:매핑규칙] — 어느 소스컬럼→어느 타겟컬럼)
//    · PK→RECORD_ID  : IdRemapper (부모 새 PK 를 자식 FK 로 치환). [찾기:IdRemapper]
//    · FK=0 "참조없음": 부모에 RECORD_ID=0 센티넬 행이 있으면 0 유지, 없으면 스킵. [찾기:센티넬]
//    · 멱등(재실행)  : 자연키 재사용/부모단위 스킵/복합키 dedup (같은 소스 재이관 시 중복 방지)
//    · 협력 클래스   : InsertValueBuilder(값 산출) · TargetRowStore(타겟 조회·쓰기) ·
//                      ConflictHandler(멱등 충돌) · SourceTableReader(소스 읽기) ·
//                      StringPaddingVerifier(자체 검증) · MigrationReportWriter(보고서)
// ════════════════════════════════════════════════════════════════════════════
// [NAIMS-ISSUE:RUNMODE] DryRun(미실행)·Trial(롤백)·Commit(커밋) 차이

/// <summary>
/// 구 NAIMS(MsSQL/Oracle) → 신규 NAIMS2(MsSQL) DB→DB 이관 실행기.
///
/// 규칙은 전부 MigrationRules(mapping_rules.json, SSOT) 에서 온다.
///   · PK → RECORD_ID 는 IDENTITY 자동 채번(INSERT 목록에서 제외), 새 값을 IdRemapper 에 기록
///   · FK 는 IdRemapper 로 부모의 새 RECORD_ID 로 치환
///   · DELETED 형 변환, COMMENT 말머리, 고정 기본값, REF_TARGET_TYPE, 단위 변환, 복호화
///   · 스니펫 blob 은 파일 로드 + 그램 변환으로 채운다
/// 배포관리·변경이력 분류는 제외한다(옵션).
/// </summary>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "타겟 연결 · 트랜잭션은 RunAsync 한 번 안에서 열고 그 finally 에서 닫는다.")]
public sealed class DbToDbExecutor
{

    private readonly DbToDbOptions _opt;
    private readonly Action<string> _log;
    private readonly CryptoContext _crypto = new();
    private readonly IdRemapper _ids = new();
    private TargetSchema _tgt = new();

    // [찾기:세대] 타겟 스키마 세대. 261103 종합묶음 1~7 이 환경마다 다르게 적용돼 있어
    //   값 규약(DELETED 0/1 vs 1/2 · 거리 km vs m · ENUM 0-based vs 1-based)이 갈린다.
    //   RunAsync 에서 실측해 넣는다. 기본값은 구세대 — 프로브 전에는 아무것도 변환하지 않는다.
    private TargetProfile _profile = TargetProfile.ForGeneration(SchemaGeneration.Legacy0);
    private SnippetContentProvider? _snips;
    private Dictionary<string, HashSet<long>>? _classScope;   // CLASS 범위 필터(테이블→허용 소스PK). null=전체
    private SqlConnection? _tcn;          // 타겟 연결 (실행 전체에서 공유)
    private SqlTransaction? _tx;          // Trial·Commit 트랜잭션
    private int _commitPhase;             // 0=커밋 전 · 1=커밋 시도 중(결과 불명) · 2=커밋 완료 — 중단 보고서 문구가 이 값을 따른다
    private RunServices? _svc;            // 타겟 연결이 열린 뒤 만드는 협력 객체 묶음

    /// <summary>실행기 생성. <paramref name="log"/> 는 진행 로그 콜백(없으면 무시).</summary>
    /// <param name="opt">소스/타겟 연결, 실행 방식, 제외 분류, CLASS 필터 등 이관 옵션.</param>
    /// <param name="log">진행 상황 로그 싱크. null 이면 로그를 버린다.</param>
    public DbToDbExecutor(DbToDbOptions opt, Action<string>? log = null)
    {
        _opt = opt;
        _log = log ?? (_ => { });
    }

    /// <summary>실행 중에만 있는 협력 객체. RunAsync 밖에서 쓰면 결함이다.</summary>
    private RunServices Svc => _svc ?? throw new InvalidOperationException("DbToDbExecutor: RunAsync 밖에서 호출됨");

    /// <summary>
    /// 이관 전체를 실행한다(비동기). 대상 테이블 선정 → 복호화 능력 확인 → 타겟 스키마 로드 →
    /// 스니펫 제공자 준비 → 타겟 연결/트랜잭션 개시 → FK 위상 순서로 테이블별 이관 → 종료 처리.
    /// 부작용: Trial·Commit 은 실제 INSERT 를 수행하며, 하나의 트랜잭션으로 묶어 자식 FK 가
    /// 부모의 신규 RECORD_ID 를 이어받게 한다. Commit 은 커밋, Trial 은 롤백(경로만 검증), DryRun 은 미실행.
    /// IdRemapper(_ids) 에 소스PK→신규 RECORD_ID 매핑을 누적하며, 예외 시 안전하게 롤백한다.
    /// </summary>
    /// <param name="ct">취소 토큰. 테이블·행 단위로 취소를 확인한다.</param>
    /// <returns>테이블별 적재/재사용/건너뜀/오류 집계를 담은 이관 리포트.</returns>
    public async Task<MigrationReport> RunAsync(CancellationToken ct = default)
    {
        _commitPhase = 0;
        var report = new MigrationReport { DryRun = _opt.IsDryRun };
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string modeLabel = ModeLabel(_opt.Mode);
        LogRunHeader(modeLabel);

        // 준비 단계(스키마·복호화 확인)에서 죽거나 취소돼도 중단 보고서를 남긴다 — 트랜잭션 구간만 감싸면 그 앞은 흔적이 없다.
        try { return await RunCoreAsync(report, modeLabel, stamp, ct); }
        catch (Exception ex) { WriteAbortReport(report, modeLabel, stamp, ex); throw; }
    }

    private async Task<MigrationReport> RunCoreAsync(MigrationReport report, string modeLabel, string stamp, CancellationToken ct)
    {

        // 1) 대상 테이블 선정: 분류 제외 + 이관제외 반영 + FK 위상 정렬
        var plans = SelectPlans();
        _log($"이관 대상 {plans.Count}개 테이블 (제외 분류: {string.Join(", ", _opt.ExcludeCategories)})");

        // 2)~4) CLASS 범위 · 복호화 능력 · 타겟 스키마 · 세대 · 스니펫 제공자
        var mode = await PrepareAsync(plans, ct);

        // 5) 타겟 연결·트랜잭션 (Trial·Commit 은 단일 트랜잭션으로 묶어 FK 신규 ID 가 이어지게 함)
        _tcn = new SqlConnection(_opt.TargetConnStr);
        await _tcn.OpenAsync(ct);
        if (_opt.Writes)
            _tx = (SqlTransaction)await _tcn.BeginTransactionAsync(ct);
        _svc = new RunServices(_opt, _log, _crypto, _ids, _tgt, _profile, _snips, _classScope, _tcn, _tx);

        bool committed = false;
        try
        {
            // 5-B) 전량 재구축이면 대상 타겟을 FK 역순(자식 → 부모)으로 비운다.
            //      같은 트랜잭션 안이라 Trial 이면 롤백되고, DryRun 이면 애초에 실행되지 않는다.
            if (_opt.RebuildTargets && _opt.Writes)
                await Svc.Store.ClearTargetsAsync(plans, ct);

            // 6) 테이블별 이관
            await MigrateAllTablesAsync(plans, report, mode, ct);

            // 6-A) Commit 은 테이블 전체 실패를 안은 채 커밋하지 않는다. 게이트는 Trial 결과만 채점하므로
            //      Commit 때만 난 실패(타임아웃 등)는 여기서 막지 않으면 일부만 적재된 표가 그대로 커밋된다.
            if (_opt.Mode == RunMode.Commit && CommitBlockReason(report) is { } blocked)
            {
                _log("!! " + blocked);
                throw new InvalidOperationException(blocked);
            }

            // 6-B) 자체 검증 — 문자열 패딩 오염. 커밋 <b>전에</b>, 같은 트랜잭션 안에서 본다.
            //      커밋한 뒤에 확인하면 이미 오염이 남은 것이고, 그때는 백필 말고 되돌릴 방법이 없다.
            if (_opt.Writes && _opt.VerifyStringPadding)
                await new StringPaddingVerifier(_log, _tcn, _tx, _tgt).VerifyNoStringPaddingAsync(plans, ct);

            // 7) 종료 처리
            committed = await FinishTransactionAsync(ct);
        }
        catch
        {
            if (_tx != null && !committed)
                try { await _tx.RollbackAsync(ct); } catch { }
            throw;
        }
        finally
        {
            _svc = null;
            _tx?.Dispose(); _tx = null;
            if (_tcn != null) { await _tcn.DisposeAsync(); _tcn = null; }
        }

        if (_snips?.Bext.Summary is { Length: > 0 } bextLine) _log("  · " + bextLine);
        _log($"완료 — 적재 {report.TotalInserted}" + (report.TotalDerivedChildren > 0 ? $" (+산출자식 {report.TotalDerivedChildren})" : "") + $" / 재사용 {report.TotalReused} / 건너뜀 {report.TotalSkipped} / 오류 {report.TotalErrors}  [{modeLabel}]");

        // 종합 보고서 파일 (접속정보·테이블별 집계·소스PK→타겟RECORD_ID 매핑·오류)
        try { var p = new MigrationReportWriter(_opt, _crypto, _ids).WriteReportFile(report, modeLabel, stamp); _log($"[보고서] {p}"); }
        catch (Exception ex) { _log("[보고서] 기록 실패 — " + ex.Message); }

        return report;
    }

    /// <summary>
    /// 예외·취소로 끝난 실행의 보고서. 종전에는 아무 파일도 남지 않아 밤샘 실행이 중간에 죽으면 사유를 로그 밖에서 찾을 수 없었다.
    /// 보고서를 못 써도 원래 예외를 가리지 않는다.
    /// </summary>
    private void WriteAbortReport(MigrationReport report, string modeLabel, string stamp, Exception ex)
    {
        try
        {
            // 예외 문구에 접속문자열이 섞여 올 수 있다(드라이버에 따라) — 파일에는 비밀번호를 남기지 않는다.
            var note = ex is OperationCanceledException ? "사용자 취소" : SecretStore.MaskInText(ExceptionText.Describe(ex));
            // 커밋 도중·직후에 죽으면 롤백했다고 단정할 수 없다 — 문구가 사실보다 앞서가지 않게 한다.
            string? status = _commitPhase switch
            {
                2 => "이 실행은 커밋까지 끝났으나 그 뒤 단계에서 오류가 났다 — 타겟 DB 에는 반영돼 있다(행 수·사후 검증으로 확인).",
                1 => "커밋 도중 중단됐다 — 커밋됐는지 확인되지 않는다. 타겟 DB 의 행 수·사후 검증으로 반영 여부를 확인하세요.",
                _ => null,
            };
            var p = new MigrationReportWriter(_opt, _crypto, _ids).WriteReportFile(report, modeLabel + " — 중단", stamp, note, status);
            _log($"[보고서] 중단 보고서 {p}");
        }
        catch (Exception wex) { _log("[보고서] 중단 보고서 기록 실패 — " + wex.Message); }
    }

    /// <summary>실행 방식의 사람이 읽는 이름.</summary>
    private static string ModeLabel(RunMode mode) => mode switch
    {
        RunMode.DryRun => "DryRun(계획만)",
        RunMode.Trial => "Trial(트랜잭션 후 롤백)",
        _ => "Commit(실제 적재)",
    };

    /// <summary>실행 방식 · 접속 대상(비밀번호 가림)을 로그 머리에 남긴다.</summary>
    private void LogRunHeader(string modeLabel)
    {
        _log($"실행 방식: {modeLabel}");
        // [NAIMS-ISSUE:DRYRUN-IDEMPOTENCY] DryRun 은 타겟 대조가 꺼져 있어 집계가 실전과 다르다 — 침묵하지 않는다.
        if (_opt.IsDryRun)
            _log("  ! DryRun 은 멱등 대조(부모단위 스킵·복합키/링크 dedup)가 꺼져 있어 " +
                 "적재/재사용/건너뜀 집계가 Trial·Commit 실전과 다를 수 있습니다.");
        _log($"소스: {DbProvider.DisplayName(_opt.SourceKind)} — {MigrationReportWriter.MaskConn(_opt.SourceConnStr)}");
        _log($"타겟: MsSQL/NAIMS2 — {MigrationReportWriter.MaskConn(_opt.TargetConnStr)}");
    }

    /// <summary>
    /// 테이블 루프 전 준비: CLASS 범위 필터 → 복호화 능력 확인 → 타겟 스키마 로드 → 세대 실측 → 스니펫 제공자.
    /// </summary>
    /// <returns>복호화 판정 결과(차단 메시지에 쓴다).</returns>
    private async Task<DecryptMode> PrepareAsync(IReadOnlyList<TablePlan> plans, CancellationToken ct)
    {
        // CLASS(함정급) 범위 필터: 선택 CLASS 서브트리 + 참조 공유데이터만
        if (_opt.ClassFilter.Count > 0)
        {
            _classScope = await new ClassScopeResolver(_opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr)
                .ComputeAsync(_opt.ClassFilter, ct);
            _log($"CLASS 범위 필터: {_opt.ClassFilter.Count}개 CLASS 선택 → 대상 {_classScope.Count}개 테이블(서브트리+참조), 그 외 제외");
        }

        // 2) 복호화 능력 확인 (복호화 불러오기 OFF 면 시도조차 안 하고 원문 그대로 이관) [찾기:복호토글]
        _crypto.DecryptionEnabled = _opt.UseDecryption;
        var mode = await _crypto.ProbeAsync(_opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr, ct);
        _log(_opt.UseDecryption
            ? $"복호화: {mode} — {_crypto.Diagnosis}"
            : "복호화: 비활성(불러오기 OFF) — 이름 컬럼을 원문 그대로 이관합니다.");

        // 3) 타겟 스키마 로드
        // 산출 자식표(STD_AI_SPECTROGRAM 등)의 스키마도 함께 읽는다.
        // [NAIMS-ISSUE:DERIVED-CHILD-SCHEMA] 계획 테이블만 읽으면 자식표 컬럼을 몰라
        //   "타겟 스키마 없음" 으로 자식행을 통째로 건너뛴다 — 표는 DB 에 멀쩡히 있는데도.
        //   실측 2026-08-19: STD_AI_SPECTROGRAM 이 존재하는데 AI 스펙트로그램이 하나도 안 생겼다.
        //   메시지가 "없다" 고 말해서 DB 를 의심하게 만들었다 — 원인은 <읽지 않은 것> 이었다.
        var schemaTables = plans.Select(p => p.TargetTable)
            .Concat(plans.Where(p => p.DerivedChild != null).Select(p => p.DerivedChild!.TargetTable))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        _tgt = await TargetSchema.LoadAsync(_opt.TargetConnStr, schemaTables, ct);

        // 3-b) 타겟 스키마 세대 실측. 섞여 있으면 MixedSchemaGenerationException 으로 중단한다 —
        //   한쪽으로 가정해 적재하면 틀린 값이 조용히 들어간다(ENUM 은 범위 검사도 통과한다).
        _profile = await TargetProfile.ProbeAsync(_opt.TargetConnStr, _log, ct);

        // 4) 스니펫 파일 제공자
        _snips = new SnippetContentProvider(_opt.SnippetRoots, _log, _opt.EmptyOnMissingFile,
                                            manual: _opt.MissingFileActions);
        return mode;
    }

    /// <summary>계획 순서(FK 위상)대로 테이블을 하나씩 이관하고 결과를 보고서에 쌓는다.</summary>
    private async Task MigrateAllTablesAsync(
        IReadOnlyList<TablePlan> plans, MigrationReport report, DecryptMode mode, CancellationToken ct)
    {
        var migrator = new TableMigrator(Svc);
        foreach (var plan in plans)
        {
            ct.ThrowIfCancellationRequested();
            var res = new TableResult { Source = plan.SourceTable, Target = plan.TargetTable };

            // CLASS 범위 필터: 스코프에 없는 테이블은 이관 대상에서 제외
            if (_classScope != null && !_classScope.ContainsKey(plan.SourceTable))
            {
                _log($"  · {plan.SourceTable}: CLASS 범위 밖 — 건너뜀");
                continue;
            }

            // 신규 DB 에서 삭제된 표(규칙 파일 retiredTargetTables)는 타겟에 실제로 없을 때만 건너뛴다 — 실패로 세지 않는다.
            if (RetiredTargets.SkipReason(plan.TargetTable, _tgt.Columns(plan.TargetTable).Count) is { } retired)
            {
                _log($"  · {plan.SourceTable} → {plan.TargetTable}: 타겟에서 삭제된 표 — 건너뜀 ({retired})");
                continue;
            }

            try
            {
                if (Svc.Source.NeedsDecryption(plan) && !_crypto.CanDecrypt)
                {
                    res.Blocked = true;
                    res.Errors.Add($"암호화 컬럼 존재 — 복호화 불가({mode}). 스킵.");
                    _log("  ! " + res.Summary);
                    report.Tables.Add(res);
                    continue;
                }
                await migrator.MigrateTableAsync(plan, res, ct);
            }
            catch (Exception ex)
            {
                // 취소는 여기서 삼키지 않는다 — 마지막 테이블에서 취소되면 루프가 끝나 다음 ThrowIfCancellationRequested 를
                // 못 만나고 그대로 커밋 단계로 넘어갈 수 있다(커밋 토큰이 이미 취소라 실제로는 롤백되지만, 의도를 코드로 못 박는다).
                if (ex is OperationCanceledException) throw;
                // 테이블 전체 실패는 사유 분류까지 남긴다 — 그래야 게이트가 승인을 막는다(SkipKind.TableFailed).
                res.RecordTableFailure(ExceptionText.Describe(ex));
            }
            _log("  " + res.Summary);
            LogErrorDetail(res);
            report.Tables.Add(res);
        }
    }

    /// <summary>
    /// Commit 을 막아야 하는지 판정한다 — 테이블 전체 실패(<see cref="SkipKind.TableFailed"/>)가 하나라도 있으면 사유를 돌려준다.
    /// 이 표들은 일부 행만 적재됐거나 아예 빠진 상태라, 커밋하면 재실행의 부모단위 스킵이 빈 곳을 메우지 못한다.
    /// 행 단위 스킵·오류는 막지 않는다(그건 게이트가 사람에게 보이는 몫이다).
    /// </summary>
    internal static string? CommitBlockReason(MigrationReport report)
    {
        var failed = report.Tables
            .Where(t => t.SkipReasons.TryGetValue(SkipKind.TableFailed, out var n) && n > 0)
            .Select(t => t.Source)
            .ToList();
        if (failed.Count == 0) return null;
        return $"테이블 전체 실패 {failed.Count}개({string.Join(", ", failed)}) — 일부만 적재된 채 커밋하지 않고 롤백합니다. " +
               "원인(타임아웃·접속 끊김 등)을 해소한 뒤 다시 실행하세요.";
    }

    /// <summary>실행 방식대로 트랜잭션을 끝낸다. Commit 은 커밋, Trial 은 롤백, DryRun 은 할 일 없음.</summary>
    /// <returns>커밋했으면 true.</returns>
    private async Task<bool> FinishTransactionAsync(CancellationToken ct)
    {
        if (_opt.Mode == RunMode.Commit)
        {
            _commitPhase = 1;
            await _tx!.CommitAsync(ct);
            _commitPhase = 2;
            _log("★ 커밋 완료 — 실제 적재됨");
            return true;
        }
        if (_opt.Mode == RunMode.Trial)
        {
            await _tx!.RollbackAsync(ct);
            _log("↩ 롤백 — 실 INSERT 경로 검증 완료 (영구 반영 없음)");
        }
        return false;
    }

    // ── 대상 선정 ──────────────────────────────────────────────────
    /// <summary>
    /// 이관 대상 테이블 플랜 목록을 만든다. JSON 분류(mapping_rules.json)에서 제외 분류에 속한
    /// 소스 테이블을 빼고, 남은 플랜을 FK 의존성 위상 순서(부모 먼저)로 정렬해 돌려준다.
    /// </summary>
    /// <returns>FK 위상 정렬된 테이블 플랜 목록(INSERT 실행 순서).</returns>
    private List<TablePlan> SelectPlans()
    {
        // JSON 분류로 제외 대상 소스 테이블 집합
        var excludedByCat = MigrationRules.Model.Plan
            .Where(p => _opt.ExcludeCategories.Contains(p.Category))
            .Select(p => p.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var all = MigrationPlan.Defaults()
            .Where(p => !excludedByCat.Contains(p.SourceTable))
            .ToList();
        return MigrationPlan.BuildOrder(all);
    }

    // ── 테이블 이관 ────────────────────────────────────────────────
    /// <summary>
    /// 오류 상세를 사유별로 묶어 남긴다.
    /// 같은 원인이 수십 행에서 반복되므로 행 번호를 떼고 묶어야 실제 원인이 드러난다.
    /// </summary>
    private void LogErrorDetail(TableResult res)
    {
        if (res.Errors.Count == 0) return;

        var groups = res.Errors
            .Select(StripRowPrefix)
            .GroupBy(m => m, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .Take(3)
            .ToList();

        foreach (var g in groups)
        {
            var msg = g.Key.Length > 300 ? g.Key[..300] + "…" : g.Key;
            _log($"      ↳ ({g.Count()}건) {msg}");
        }

        // 수집은 테이블당 20건에서 멈춘다 — 건수가 실제보다 적을 수 있음을 알린다.
        if (res.Errors.Count >= TableMigrator.ErrorSampleLimit)
            _log($"      ↳ (오류 표본 {TableMigrator.ErrorSampleLimit}건에서 수집 중단 — 실제 건너뜀 {res.Skipped}건 기준으로 판단)");
    }

    /// <summary>"행 PK=123 스킵: 사유" → "사유". 사유별 집계를 위해 행 식별자를 뗀다.</summary>
    private static string StripRowPrefix(string m)
    {
        if (!m.StartsWith("행 PK=", StringComparison.Ordinal)) return m;
        int i = m.IndexOf(": ", StringComparison.Ordinal);
        return i >= 0 ? m[(i + 2)..] : m;
    }
}
