using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// ════════════════════════════════════════════════════════════════════════════
//  [가이드:세션] [GUIDE:MIGRATION-SESSION] [찾기:세션] [찾기:게이트] [찾기:원버튼]
//  ▣ 이 파일 = 이관 전 과정을 하나의 "세션"으로 묶는 오케스트레이터.
//
//    [1] 연결 점검 ─G1→ [2] 매핑 리스트 ─G2→ [3] DryRun ─G3→ [4] Trial ─G4(사람)→
//    [5] Commit → [6] 사후 검증 + 레코드 매핑 리스트
//
//  ▶ 원버튼은 [1]~[4] 까지만 무인 실행한다(RunRehearsalAsync). [5] 앞에서 반드시 멈춘다.
//    되돌릴 수 없는 단계이고, Trial 결과를 사람이 보고 판단해야 "피드백"이 성립하기 때문이다.
//  ▶ G1~G3 은 자동 판정, G4 는 자동 채점 + 사람 승인. 승인 후 [5][6]은 다시 무인으로 끝까지 간다.
//  ▶ ★DryRun 집계를 합격 기준으로 쓰지 않는다★ — DryRun 은 멱등 대조가 꺼져 있어
//    적재/재사용/건너뜀이 실전과 다르다(DbToDbExecutor 주석 참조). G3 은 오류·차단만 본다.
//  ▶ Trial 과 Commit 사이에 소스가 바뀌면 Trial 결과가 무효다 → 소스 지문(SourceFingerprint)을
//    Trial 직후 찍어두고 Commit 직전 재확인해 불일치면 커밋을 거부한다. [찾기:소스지문]
// ════════════════════════════════════════════════════════════════════════════

/// <summary>
/// 연결 점검 → 매핑 리스트 → DryRun → Trial → (사람 게이트) → Commit → 사후 검증까지
/// 한 세션으로 묶어 실행하고, 모든 산출물을 하나의 세션 폴더에 남긴다.
/// </summary>
public sealed partial class MigrationSession
{
    private readonly DbToDbOptions _base;
    private readonly SessionOptions _sopt;
    private readonly Action<string> _log;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>세션 식별자(폴더명에 쓰인다).</summary>
    public string SessionId { get; }

    /// <summary>이 세션의 산출물 폴더.</summary>
    public string Dir { get; }

    /// <summary>
    /// 이 세션이 리허설 때 고정한 타겟 접속 문자열. Commit 은 이 값으로 실행된다 —
    /// 승인 창이 지금 화면의 타겟을 보여 주면 승인한 곳과 쓰는 곳이 갈리므로 호출부가 대조한다.
    /// </summary>
    public string TargetConnStr => _base.TargetConnStr;

    public PreflightReport? Preflight { get; private set; }
    public SchemaMapResult? SchemaMap { get; private set; }
    public MigrationReport? DryRunReport { get; private set; }
    public MigrationReport? TrialReport { get; private set; }
    public MigrationReport? CommitReport { get; private set; }
    public SourceFingerprint? Fingerprint { get; private set; }

    /// <summary>dedup 키 고유성 검사 결과(2단계 산출).</summary>
    public List<DedupKeyAudit.KeyAudit> KeyAudits { get; private set; } = new();

    public GateScore? G1 { get; private set; }
    public GateScore? G2 { get; private set; }
    public GateScore? G3 { get; private set; }
    public GateScore? G4 { get; private set; }

    /// <summary>리허설([1]~[4])이 전부 끝나고 G4 까지 채점됐는지 — Commit 진입 전제.</summary>
    public bool RehearsalComplete { get; private set; }

    private const int TotalStages = 7;

    /// <param name="options">이관 옵션(실행 방식은 단계마다 세션이 바꿔 쓴다).</param>
    /// <param name="sessionOptions">세션 동작 옵션(없으면 기본값).</param>
    /// <param name="log">진행 로그 싱크.</param>
    public MigrationSession(DbToDbOptions options, SessionOptions? sessionOptions = null, Action<string>? log = null)
    {
        _base = options;
        _sopt = sessionOptions ?? new SessionOptions();
        _log = log ?? (_ => { });
        SessionId = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        Dir = Path.Combine(AppContext.BaseDirectory, "logs", "session_" + SessionId);
        Directory.CreateDirectory(Dir);
    }

    // ════════════════════════════════════════════════════════════
    //  리허설 — [1] 연결 → [2] 매핑 → [3] DryRun → [4] Trial → G4 채점
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// Commit 직전까지를 무인으로 실행한다. 게이트에서 막히면 그 단계에서 멈추고 false 를 돌려준다.
    /// 부작용: [4] Trial 은 실제 INSERT 후 롤백이므로 타겟 IDENTITY 시퀀스를 소비한다.
    /// </summary>
    /// <returns>G4 까지 도달해 통과했으면 true(=Commit 승인을 물을 수 있는 상태).</returns>
    public async Task<bool> RunRehearsalAsync(
        IProgress<StageProgress>? progress = null, CancellationToken ct = default)
    {
        RehearsalComplete = false;
        WriteSessionHeader();

        // ── [1] 연결 점검 ──
        progress?.Report(new StageProgress(Stage.Connect, 1, TotalStages, "연결·복호화·파일망 점검"));
        _log("═══ [1/7] 연결 점검 ═══");
        Preflight = await new DbToDbPreflight(_base, _log).RunAsync(ct);
        G1 = ScoreG1(Preflight);
        WriteJson("01_preflight.json", new
        {
            sourceOk = Preflight.SourceOk, sourceMsg = Preflight.SourceMsg,
            targetOk = Preflight.TargetOk, targetMsg = Preflight.TargetMsg,
            decryptMode = Preflight.DecryptMode.ToString(),
            canDecrypt = Preflight.CanDecrypt, decryptMsg = Preflight.DecryptMsg,
            blockedTables = Preflight.EncryptedBlocked,
            roots = Preflight.Roots.Select(r => new { root = r.Root, ok = r.Ok, files = r.Files }),
            snippets = Preflight.Snippets.Select(s => new { table = s.Table, referenced = s.Referenced, found = s.Found }),
            gate = Describe(G1),
        });
        _log(G1.ToText());
        if (!G1.Pass) { _log("‼ G1 차단 — 연결 문제를 해결한 뒤 다시 실행하세요."); return false; }

        // ── [2] 매핑 리스트 ──
        progress?.Report(new StageProgress(Stage.Mapping, 2, TotalStages, "전 테이블 컬럼 매핑 리스트 생성"));
        _log("═══ [2/7] 매핑 리스트 생성 ═══");
        SchemaMap = await MappingExporter.BuildSchemaMapAsync(_base, _log, ct);
        foreach (var p in MappingExporter.WriteSchemaMap(SchemaMap, Dir)) _log("  [매핑] " + p);

        // [찾기:dedup감사] 키가 고유하지 않으면 dedup 은 중복 방지가 아니라 행 삭제가 된다.
        //   그 손실은 스킵도 오류도 아닌 "재사용" 으로 집계돼 뒤 게이트에 전혀 걸리지 않는다.
        //   그래서 실행 전에, 소스에서 직접 세어 여기서 막는다.
        KeyAudits = await DedupKeyAudit.RunAsync(_base, SchemaMap, _log, ct);
        WriteText("02_dedup_keys.tsv", BuildKeyAuditTsv(KeyAudits));

        G2 = ScoreG2(SchemaMap, KeyAudits);
        WriteJson("02_gate_mapping.json", Describe(G2));
        _log(G2.ToText());
        if (!G2.Pass) { _log("‼ G2 차단 — 매핑 문제를 해결한 뒤 다시 실행하세요."); return false; }

        // ── [3] DryRun ──
        if (_sopt.RunDryRun)
        {
            progress?.Report(new StageProgress(Stage.DryRun, 3, TotalStages, "DryRun — 읽기·복호·FK 치환 검증 (쓰기 없음)"));
            _log("═══ [3/7] DryRun ═══");
            DryRunReport = await new DbToDbExecutor(_base.CloneWith(RunMode.DryRun), _log).RunAsync(ct);
            G3 = ScoreG3(DryRunReport);
            WriteJson("03_dryrun.json", Summarize(DryRunReport, G3));
            _log(G3.ToText());
            if (!G3.Pass) { _log("‼ G3 차단 — DryRun 오류를 해결한 뒤 다시 실행하세요."); return false; }
        }
        else _log("═══ [3/7] DryRun 생략 (옵션) ═══");

        // ── [4] Trial ──
        progress?.Report(new StageProgress(Stage.Trial, 4, TotalStages, "Trial — 실제 INSERT 후 롤백 (리허설)"));
        _log("═══ [4/7] Trial (INSERT 후 롤백) ═══");
        TrialReport = await new DbToDbExecutor(_base.CloneWith(RunMode.Trial), _log).RunAsync(ct);

        // [찾기:소스지문] Trial 시점의 소스 상태를 찍어 둔다 — Commit 직전에 대조한다.
        Fingerprint = await TakeFingerprintAsync(ct);

        // ── G4 채점 ──
        progress?.Report(new StageProgress(Stage.Gate, 5, TotalStages, "게이트 채점 — 사람 승인 대기"));
        G4 = ScoreG4(TrialReport);
        WriteJson("04_trial.json", Summarize(TrialReport, G4));
        // [찾기:빈파일목록] 리허설 단계에서도 남긴다 — 승인 전에 "무엇이 비는지" 를 보고 판단해야 한다.
        foreach (var f in MappingExporter.WriteMissingFileList(TrialReport, Dir, "04_missing_files"))
            _log("  [빈파일] " + f);
        WriteText("04_gate.txt", G4.ToText());
        _log(G4.ToText());

        RehearsalComplete = true;
        _log(G4.Pass
            ? "★ 리허설 통과 — [실제 이관] 승인 단계로 진행할 수 있습니다."
            : "‼ G4 차단 — 아래 차단 항목을 해소하기 전에는 실제 이관을 권하지 않습니다.");
        return G4.Pass;
    }

    // ════════════════════════════════════════════════════════════
    //  실제 이관 — [5] Commit → [6] 검증 + 레코드 매핑
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// 승인된 리허설 결과를 근거로 실제 이관을 수행하고, 사후 검증과 레코드 매핑 리스트까지 만든다.
    ///
    /// 안전장치: Commit 직전에 소스 지문을 다시 찍어 Trial 시점과 다르면 <b>커밋하지 않는다</b>.
    /// 리허설이 검증한 것과 다른 데이터를 넣는 일을 막기 위함이다.
    /// </summary>
    /// <param name="approver">승인자 표기(보고서·감사 추적용).</param>
    /// <returns>커밋까지 마쳤으면 true.</returns>
    public async Task<bool> RunCommitAsync(
        string approver, IProgress<StageProgress>? progress = null, CancellationToken ct = default)
    {
        if (!RehearsalComplete)
        {
            _log("‼ 리허설을 먼저 완료해야 합니다(Commit 은 Trial 결과를 근거로만 진행).");
            return false;
        }

        // ── 소스 지문 재확인 ──
        progress?.Report(new StageProgress(Stage.Commit, 6, TotalStages, "소스 변경 여부 재확인"));
        if (!await SourceUnchangedSinceTrialAsync(ct)) return false;

        // ── [5] Commit ──
        progress?.Report(new StageProgress(Stage.Commit, 6, TotalStages, "실제 이관 (커밋)"));
        _log("═══ [5/7] Commit (실제 적재) ═══");
        _log($"  승인자: {approver}");
        _idsBeforeCommit = await ReadMaxRecordIdsAsync(ct);
        CommitReport = await new DbToDbExecutor(_base.CloneWith(RunMode.Commit), _log).RunAsync(ct);
        WriteJson("05_commit.json", Summarize(CommitReport, null));
        WriteApproval(approver);

        // ── [6] 검증 + 레코드 매핑 ──
        progress?.Report(new StageProgress(Stage.Verify, 7, TotalStages, "사후 검증 + 레코드 매핑 리스트"));
        _log("═══ [6/7] 사후 검증 ═══");
        var verify = await VerifyAsync(CommitReport, ct);
        WriteJson("06_verify.json", verify);
        foreach (var line in verify.Lines) _log("  " + line);

        _log("═══ [7/7] 레코드 매핑 리스트 ═══");
        foreach (var p in MappingExporter.WriteRecordMap(CommitReport, Dir)) _log("  [매핑] " + p);
        foreach (var f in MappingExporter.WriteMissingFileList(CommitReport, Dir))
            _log("  [빈파일] " + f + "  ← 파일 확보 후 이 행들을 다시 채우세요");

        WriteText("00_summary.txt", BuildFinalSummary(verify, approver));
        _log($"★ 세션 완료 — 산출물 폴더: {Dir}");
        return true;
    }

    /// <summary>Commit 직전 소스 지문을 다시 찍어 Trial 시점과 대조한다. 다르면 중단 사유를 남기고 false.</summary>
    private async Task<bool> SourceUnchangedSinceTrialAsync(CancellationToken ct)
    {
        _log("═══ [5/7] Commit 전 소스 지문 대조 ═══");
        var now = await TakeFingerprintAsync(ct);
        // 변경 목록, 또는 비교 자체를 못 한 사유(빈 지문은 「차이 없음」이 아니라 측정 불능이다).
        var diff = SourceFingerprint.AbortReasons(Fingerprint, now);
        if (diff.Count > 0)
        {
            _log("‼ 소스가 Trial 이후 변경되었거나 변경 여부를 확인할 수 없습니다 — 커밋을 중단합니다:");
            foreach (var d in diff.Take(20)) _log("    · " + d);
            WriteText("05_aborted_fingerprint.txt",
                "Trial 이후 소스 변경(또는 확인 불능)으로 커밋 중단\n\n" + string.Join("\n", diff));
            return false;
        }
        _log($"  ✓ 소스 지문 일치 ({now.Tables.Count}개 테이블)");
        return true;
    }

    /// <summary>승인 기록 — 감사 추적.</summary>
    private void WriteApproval(string approver)
    {
        WriteJson("04_gate_approval.json", new
        {
            approver,
            approvedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            gatePassed = G4?.Pass ?? false,
            blockedChecks = G4?.Checks.Where(c => !c.Pass && c.Blocking).Select(c => c.Name).ToList()
                            ?? new List<string>(),
            warnedChecks = G4?.Checks.Where(c => !c.Pass && !c.Blocking).Select(c => c.Name).ToList()
                           ?? new List<string>(),
            target = MaskConn(_base.TargetConnStr),
        });
    }

    // ════════════════════════════════════════════════════════════
    //  소스 지문
    // ════════════════════════════════════════════════════════════

    /// <summary>
    /// [찾기:소스지문] 대상 테이블마다 (행수, 최소 PK, 최대 PK)를 읽어 지문을 만든다.
    /// 값싸면서도 "그 사이 데이터가 바뀌었는가"를 실용적으로 잡는다.
    /// </summary>
    private async Task<SourceFingerprint> TakeFingerprintAsync(CancellationToken ct)
    {
        var fp = new SourceFingerprint();
        var plans = MigrationPlan.BuildOrder(MigrationPlan.Defaults());

        try
        {
            await using var cn = DbProvider.CreateConnection(_base.SourceKind, _base.SourceMode, _base.SourceConnStr);
            await cn.OpenAsync(ct);

            foreach (var p in plans)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var q = DbProvider.QuoteIdent(_base.SourceKind, p.SourceTable);
                    var pk = DbProvider.QuoteColumn(_base.SourceKind, p.SourcePk);
                    await using var cmd = cn.CreateCommand();
                    cmd.CommandText = $"SELECT COUNT(*), MIN({pk}), MAX({pk}) FROM {q}";
                    cmd.CommandTimeout = 60;
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    if (await r.ReadAsync(ct))
                    {
                        var n = Convert.ToString(r.GetValue(0));
                        var lo = r.IsDBNull(1) ? "-" : Convert.ToString(r.GetValue(1));
                        var hi = r.IsDBNull(2) ? "-" : Convert.ToString(r.GetValue(2));
                        fp.Tables[p.SourceTable] = $"{n}/{lo}/{hi}";
                    }
                }
                catch
                {
                    // 개별 테이블 실패는 지문에서 제외한다(대조 시 "조회 실패"로 드러난다).
                }
            }
        }
        catch (Exception ex)
        {
            _log("  ! 소스 지문 채취 실패 — " + ex.Message);
        }
        return fp;
    }

    // ════════════════════════════════════════════════════════════
    //  산출물
    // ════════════════════════════════════════════════════════════

    private void WriteSessionHeader()
    {
        WriteJson("00_session.json", new
        {
            sessionId = SessionId,
            startedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            source = new
            {
                kind = DbProvider.DisplayName(_base.SourceKind),
                mode = DbProvider.ModeName(_base.SourceMode),
                conn = MaskConn(_base.SourceConnStr),
            },
            target = new { conn = MaskConn(_base.TargetConnStr) },
            options = new
            {
                excludeCategories = _base.ExcludeCategories.ToArray(),
                maxRowsPerTable = _base.MaxRowsPerTable,
                useDecryption = _base.UseDecryption,
                classFilter = _base.ClassFilter.ToArray(),
                forceReimport = _base.ForceReimportTables.ToArray(),
                classificationRoot = _base.ClassificationRoot,
                runDryRun = _sopt.RunDryRun,
                verifyIdempotencyByRerun = _sopt.VerifyIdempotencyByRerun,
            },
        });
        _log($"세션 시작 — {SessionId}");
        _log($"산출물 폴더: {Dir}");
    }

    private static object Summarize(MigrationReport r, GateScore? gate) => new
    {
        dryRun = r.DryRun,
        totals = new
        {
            inserted = r.TotalInserted,
            reused = r.TotalReused,
            skipped = r.TotalSkipped,
            errors = r.TotalErrors,
        },
        tables = r.Tables.Select(t => new
        {
            source = t.Source,
            target = t.Target,
            sourceRows = t.SourceRows,
            inserted = t.Inserted,
            reused = t.Reused,
            skipped = t.Skipped,
            blocked = t.Blocked,
            derivedChildren = t.DerivedChildren,
            skipReasons = t.SkipReasons,
            partialSkipWarnings = t.PartialSkipWarnings,
            dedupDisabledColumns = t.DedupDisabledColumns,
            dedupUnusableWarnings = t.DedupUnusableWarnings,
            errors = t.Errors,
            frameDuplicateCandidates = t.FrameDuplicateCandidates,
            pendingFrameDuplicates = t.PendingFrameDuplicateCount,
        }),
        gate = gate == null ? null : Describe(gate),
    };

    private static object Describe(GateScore g) => new
    {
        name = g.Name,
        pass = g.Pass,
        blocked = g.Blocked,
        warnings = g.Warnings,
        checks = g.Checks.Select(c => new
        {
            name = c.Name, value = c.Value, expected = c.Expected,
            pass = c.Pass, blocking = c.Blocking, level = c.Level, detail = c.Detail,
        }),
    };

    private string BuildFinalSummary(VerifyResult v, string approver)
    {
        var sb = new StringBuilder();
        sb.AppendLine("════════════════════════════════════════════════════════════");
        sb.AppendLine($"  NAIMS → NAIMS2 이관 세션 요약   [{SessionId}]");
        sb.AppendLine("════════════════════════════════════════════════════════════");
        sb.AppendLine($"  소스   : {DbProvider.DisplayName(_base.SourceKind)} · {DbProvider.ModeName(_base.SourceMode)}  {MaskConn(_base.SourceConnStr)}");
        sb.AppendLine($"  타겟   : {MaskConn(_base.TargetConnStr)}");
        sb.AppendLine($"  승인자 : {approver}");
        sb.AppendLine();

        foreach (var g in new[] { G1, G2, G3, G4 })
            if (g != null) sb.AppendLine(g.ToText());

        if (CommitReport is { } c)
        {
            sb.AppendLine("── 커밋 결과 ──");
            foreach (var t in c.Tables)
                sb.AppendLine("  " + t.Summary);
            sb.AppendLine($"  합계 — 적재 {c.TotalInserted:N0} / 재사용 {c.TotalReused:N0} / " +
                          $"건너뜀 {c.TotalSkipped:N0} / 오류 {c.TotalErrors}");
            sb.AppendLine();
        }

        sb.AppendLine("── 사후 검증 ──");
        foreach (var line in v.Lines) sb.AppendLine("  " + line);
        sb.AppendLine();
        sb.AppendLine("── 산출물 ──");
        foreach (var f in Directory.GetFiles(Dir).OrderBy(f => f))
            sb.AppendLine("  " + Path.GetFileName(f));
        return sb.ToString();
    }

    private void WriteJson(string name, object payload)
    {
        try { File.WriteAllText(Path.Combine(Dir, name), JsonSerializer.Serialize(payload, Json), new UTF8Encoding(false)); }
        catch (Exception ex) { _log($"  ! 산출물 기록 실패({name}) — {ex.Message}"); }
    }

    private void WriteText(string name, string text)
    {
        try { File.WriteAllText(Path.Combine(Dir, name), text, new UTF8Encoding(false)); }
        catch (Exception ex) { _log($"  ! 산출물 기록 실패({name}) — {ex.Message}"); }
    }

    /// <summary>접속문자열에서 비밀번호만 가린다(산출물 노출 방지).</summary>
    private static string MaskConn(string conn) => RawCollectMigrator.Infrastructure.SecretStore.Mask(conn);
}
