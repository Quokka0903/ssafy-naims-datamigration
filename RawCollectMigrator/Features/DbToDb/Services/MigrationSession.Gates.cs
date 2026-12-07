using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

// 게이트 채점(G1 연결 · G2 매핑 · G3 DryRun · G4 Trial).
public sealed partial class MigrationSession
{

    // ════════════════════════════════════════════════════════════
    //  게이트 채점
    // ════════════════════════════════════════════════════════════

    /// <summary>G1 — 연결·복호화·파일망. 하나라도 막히면 이후 단계가 무의미하다.</summary>
    private static GateScore ScoreG1(PreflightReport p)
    {
        var g = new GateScore { Name = "G1 연결 점검" };
        g.Add("소스 연결", p.SourceOk ? "성공" : "실패", "성공", p.SourceOk, true, p.SourceMsg);
        g.Add("타겟 연결", p.TargetOk ? "성공" : "실패", "성공", p.TargetOk, true, p.TargetMsg);
        // [찾기:타겟판정] 접속이 되는 것과 "이관할 NAIMS2 DB 인 것" 은 다르다. 2026-12-01 에 타겟이 master 인 채로
        //   G1 이 통과했고, 매핑이 22개 표 전부 무너진 뒤에야 G2 에서 막혔다. 세대 판정까지 G1 에서 막는다.
        if (p.TargetOk)
            g.Add("타겟 DB 판정", p.GenerationOk ? p.GenerationMsg : "이관 불가", "NAIMS2 · 세대 판정됨",
                  p.GenerationOk, true, p.GenerationOk ? "" : p.GenerationMsg);
        g.Add("이름 복호화", p.CanDecrypt ? $"가능({p.DecryptMode})" : $"불가({p.DecryptMode})", "가능",
              p.CanDecrypt, true,
              p.CanDecrypt ? p.DecryptMsg
                           : "복호화 불가 시 암호화 테이블이 전량 차단됩니다. " +
                             "이미 평문으로 dump 된 소스라면 [복호화 불러오기]를 꺼서 원문 그대로 이관하세요.");

        int badRoots = p.Roots.Count(r => !r.Ok);
        g.Add("파일 루트 접근", badRoots == 0 ? $"{p.Roots.Count}곳 정상" : $"{badRoots}곳 실패", "전부 정상",
              badRoots == 0, true,
              badRoots == 0 ? "" : "스니펫·영상 파일을 읽을 수 없으면 blob 컬럼이 비어 이관됩니다.");

        int failedProbe = p.Snippets.Count(s => s.Referenced < 0);
        g.Add("스니펫 참조 조회", failedProbe == 0 ? "정상" : $"{failedProbe}개 테이블 조회 실패", "정상",
              failedProbe == 0, true,
              failedProbe == 0 ? "" : "조회 실패를 '참조 0건 통과'로 오판하지 않도록 차단합니다.");

        foreach (var s in p.Snippets.Where(s => s.Referenced > 0))
        {
            double rate = (double)s.Found / s.Referenced;
            g.Add($"파일 확보율 {s.Table}", $"{s.Found}/{s.Referenced} ({rate:P0})", "> 0",
                  s.Found > 0, false,
                  s.Found == 0 ? "참조 파일을 하나도 못 찾았습니다 — 루트 경로를 확인하세요." : "");
        }
        return g;
    }

    /// <summary>dedup 키 검사 결과를 표로 남긴다(검증 산출물).</summary>
    private static string BuildKeyAuditTsv(List<DedupKeyAudit.KeyAudit> keys)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join("\t", "소스테이블", "방식", "대조행", "고유조합", "유실예상", "제외행", "판정", "키컬럼", "비고"));
        foreach (var k in keys)
            sb.AppendLine(string.Join("\t", k.SourceTable, k.Kind, k.Rows, k.Combos, k.Collapse,
                                      k.Skipped, k.Verdict, string.Join(", ", k.Columns), k.Error ?? ""));
        return sb.ToString();
    }

    /// <summary>G2 — 매핑. 타겟 미확정·플랜 오류·dedup 키 붕괴는 차단, 미결 규칙은 경고.</summary>
    private static GateScore ScoreG2(SchemaMapResult m, List<DedupKeyAudit.KeyAudit> keys)
    {
        var g = new GateScore { Name = "G2 매핑 리스트" };

        // [NAIMS-ISSUE:DEDUP-KEY-VERIFY] 키가 고유하지 않으면 그 차이만큼 행이 사라진다.
        //   실측 TR_FRAME 495행 → 3행(492 유실)이 "재사용 492건" 으로 위장됐다.
        //   이건 자료 문제가 아니라 계획 오류라 반드시 막는다.
        var collapsing = keys.Where(k => k.Collapse > 0).ToList();
        long lost = collapsing.Sum(k => k.Collapse);
        g.Add("dedup 키 붕괴", collapsing.Count == 0 ? "0" : $"{collapsing.Count}개 표 / {lost:N0}행",
              "0", collapsing.Count == 0, true,
              collapsing.Count == 0 ? ""
              : "키가 고유하지 않아 그만큼 행이 사라집니다(스킵이 아니라 '재사용' 으로 집계돼 뒤 게이트가 못 잡습니다). "
                + string.Join(" / ", collapsing.Take(4).Select(k =>
                    $"{k.SourceTable} {k.Rows:N0}→{k.Combos:N0} [{string.Join(",", k.Columns)}]"))
                + " — MigrationPlan 의 DedupKeyColumns 를 고치거나 비우세요.");

        var keyErrors = keys.Where(k => k.Error != null).ToList();
        if (keyErrors.Count > 0)
            g.Add("dedup 키 검사 실패", keyErrors.Count.ToString(), "0", false, true,
                  string.Join(" / ", keyErrors.Take(3).Select(k => $"{k.SourceTable}: {k.Error}")));

        g.Add("dedup 키 대조 제외행", keys.Sum(k => k.Skipped).ToString("N0"), "참고", true, false,
              "키 값이 비어 대조에서 빠지는 행 수입니다 — 이 행들은 항상 INSERT 됩니다(재실행 시 중복 가능).");

        g.Add("타겟 미확정 테이블", m.UndecidedTargets.ToString(), "0",
              m.UndecidedTargets == 0, true, "타겟이 정해지지 않은 테이블은 이관할 수 없습니다.");

        // dedup 키 부재는 재실행 중복 위험이라 사람이 반드시 봐야 한다.
        int dedupProblems = m.Problems.Count(s => s.Contains("dedup 키"));
        g.Add("dedup 키 부재", dedupProblems.ToString(), "0",
              dedupProblems == 0, true,
              dedupProblems == 0 ? "" : "복합키 멱등이 꺼져 재실행 시 중복 INSERT 가 발생합니다.");

        int planProblems = m.Problems.Count(s => s.Contains("플랜"));
        g.Add("플랜 컬럼 오류", planProblems.ToString(), "0",
              planProblems == 0, true,
              planProblems == 0 ? "" : "PK/FK 컬럼명이 실제 소스 스키마와 다릅니다 — MigrationPlan 을 교정하세요.");

        int other = m.Problems.Count - dedupProblems - planProblems;
        g.Add("기타 매핑 문제", other.ToString(), "0", other == 0, false);
        g.Add("미결 판정 컬럼", m.Pending.ToString(), "0", m.Pending == 0, false,
              "규칙이 '미결'인 컬럼은 NULL 이거나 행 스킵으로 처리됩니다.");
        g.Add("소스에만 있는 컬럼", m.Unmapped.ToString(), "참고", true, false,
              "타겟 대응이 없어 버려지는 컬럼 수입니다(정상일 수 있음).");
        g.Add("매핑 컬럼 총수", m.TotalRows.ToString("N0"), "> 0", m.TotalRows > 0, true);
        return g;
    }

    /// <summary>
    /// G3 — DryRun. <b>집계(적재/재사용/건너뜀)는 보지 않는다</b>: DryRun 은 멱등 대조가 꺼져 있어
    /// 실전과 다르다. 오류와 차단만 판정한다.
    /// </summary>
    private static GateScore ScoreG3(MigrationReport r)
    {
        var g = new GateScore { Name = "G3 DryRun" };
        int blocked = r.Tables.Count(t => t.Blocked);
        g.Add("차단 테이블", blocked.ToString(), "0", blocked == 0, true,
              blocked == 0 ? "" : string.Join(", ", r.Tables.Where(t => t.Blocked).Select(t => t.Source)));

        // [NAIMS-ISSUE:GATE-SEVERITY] 오류를 성격으로 나눈다.
        //   · 코드·매핑 결함(타입변환·미선언FK·규칙없음·정체불명 예외) → 우리가 고쳐야 한다. 차단.
        //   · 자료 문제(참조 파일 부재·소스 고아 FK) → 우리가 고칠 수 없다. 사람이 판단할 경고.
        //   예전에는 둘을 합쳐 "오류 0" 을 차단 기준으로 썼는데, 파일 몇 건 없다고 700행 이관이
        //   통째로 막혔다. 안전장치가 일을 막기만 하면 결국 꺼버리게 된다.
        int Sum(string kind) => SumSkips(r, kind);

        int codeErrors = CountCodeDefects(r);
        g.Add("코드·매핑 결함", codeErrors.ToString(), "0", codeErrors == 0, true,
              codeErrors == 0 ? "" : "타입 변환·미선언 FK·규칙 없음·정체불명 예외·테이블 전체 실패 — 매핑 계획을 고쳐야 합니다.");

        int missing = Sum(SkipKind.MissingFile);
        if (missing > 0)
            g.Add("참조 파일 부재", missing.ToString(), "0", false, false,
                  "스니펫·영상 파일이 없어 해당 행을 건너뜁니다. 자료를 구해 오거나, " +
                  "빠진 채로 진행할지 승인 단계에서 판단하세요.");

        int fkMissing = Sum(SkipKind.FkParentMissing);
        if (fkMissing > 0)
            g.Add("FK 부모 미이관", fkMissing.ToString(), "0", false, false,
                  "부모가 없어 자식이 빠집니다. 부모가 파일 부재로 스킵된 연쇄인지, " +
                  "소스 자체의 고아 FK 인지 구분해 판단하세요(후자는 소스 데이터 문제).");

        g.Add("소스 읽기", $"{r.Tables.Sum(t => t.SourceRows):N0}행", "> 0",
              r.Tables.Sum(t => t.SourceRows) > 0, true);
        g.Add("주의", "집계는 실전과 다름", "참고", true, false,
              "DryRun 은 멱등 대조가 꺼져 있어 적재/재사용/건너뜀 수치를 신뢰하면 안 됩니다.");
        return g;
    }

    /// <summary>G4 — Trial. 실제 INSERT 경로를 통과한 결과라 이것이 진짜 판정이다.</summary>
    private GateScore ScoreG4(MigrationReport r)
    {
        var g = new GateScore { Name = "G4 Trial (실제 이관 승인 판정)" };

        AddG4DefectChecks(g, r);
        AddG4DecisionNotes(g, r);
        AddG4SkipChecks(g, r);
        AddG4IdempotencyChecks(g, r);
        AddG4VolumeChecks(g, r);

        return g;
    }

    /// <summary>테이블 전체에서 그 사유로 스킵된 행 수.</summary>
    private static int SumSkips(MigrationReport r, string kind) =>
        r.Tables.Sum(t => t.SkipReasons.TryGetValue(kind, out var n) ? n : 0);

    /// <summary>
    /// 「우리가 고쳐야 하는 결함」 건수 — 게이트 차단 기준. 자료 문제(참조 파일 부재·소스 고아 FK)는 넣지 않는다.
    /// [NAIMS-ISSUE:TABLE-FAILURE-GATE] 테이블 전체 실패도 여기에 든다: 한 표가 통째로 빠진 채 승인되면
    /// 커밋 때 그 표의 일부 행만 들어가 부모단위 스킵이 재실행에서 나머지를 영구 누락시킬 수 있다.
    /// G3(DryRun)과 G4(Trial)가 같은 기준을 쓰도록 한 곳에 둔다.
    /// </summary>
    internal static int CountCodeDefects(MigrationReport r) =>
          SumSkips(r, SkipKind.TypeCast)
        + SumSkips(r, SkipKind.FkUndeclared)
        + SumSkips(r, SkipKind.NoRule)
        + SumSkips(r, SkipKind.RuleNotImplemented)
        + SumSkips(r, SkipKind.Exception)
        + SumSkips(r, SkipKind.TableFailed);

    /// <summary>G4 — 차단 테이블 · 코드/매핑 결함 · 오류 표본 수.</summary>
    internal static void AddG4DefectChecks(GateScore g, MigrationReport r)
    {
        int blocked = r.Tables.Count(t => t.Blocked);
        g.Add("차단 테이블", blocked.ToString(), "0", blocked == 0, true,
              blocked == 0 ? "" : string.Join(", ", r.Tables.Where(t => t.Blocked).Select(t => t.Source)));


        // [NAIMS-ISSUE:GATE-ERROR-DOUBLECOUNT] r.TotalErrors 는 '독립된 오류 수'가 아니다.
        //   행이 스킵될 때마다 그 사유가 Errors 에 표본으로도 쌓인다(테이블당 20건 상한).
        //   그래서 예전에는 같은 사건을 아래에서 '경고'로 세고 여기서 다시 '차단'으로 셌다 —
        //   실측 로그에서 "오류 58 → 차단" 인데 그 58 이 전부 파일부재·FK 스킵의 표본이었다.
        //   안전장치가 자기 경고를 차단 사유로 되먹임하면 사람은 결국 그것을 꺼 버린다.
        //   차단은 '우리가 고쳐야 하는 결함' 에만 건다. 총 오류 표본 수는 참고로만 보여 준다.
        int codeErrors = CountCodeDefects(r);
        g.Add("코드·매핑 결함", codeErrors.ToString(), "0", codeErrors == 0, true,
              codeErrors == 0 ? "" : "타입변환·미선언FK·규칙없음·정체불명 예외·테이블 전체 실패 — 도구를 고쳐야 합니다.");
        g.Add("오류 표본 수", r.TotalErrors.ToString(), "참고", true, false,
              r.TotalErrors == 0 ? "" : "스킵 사유 표본을 포함한 수치입니다(테이블당 20건 상한) — 아래 사유별 건수를 보세요.");
    }

    /// <summary>G4 — 자료 문제와 사람이 이미 정한 것(빈 값 적재 · 충돌 · 덮어쓰기 · 버림).</summary>
    private static void AddG4DecisionNotes(GateScore g, MigrationReport r)
    {
        // [NAIMS-ISSUE:GATE-SEVERITY] 자료 문제는 경고 — 우리가 코드로 고칠 수 없고,
        //   "빠진 채로 갈지" 는 사람이 정할 문제다. 대신 건수를 정확히 보여 준다.
        // [찾기:파일부재해결] 건수만 통보하지 않는다 — 어떻게 할지 <여기서 정할 수 있다> 고 말해 준다.
        //   "파일이 없다" 는 아직 못 받아온 것일 수도, 폐기된 것일 수도 있는데 도구는 구별하지 못한다.
        //   그래서 기본값(빈 값 적재)만 알리고 끝내면, 사람은 정할 수 있다는 사실조차 모른 채 넘어간다.
        int emptyFilled = r.Tables.Sum(t => t.MissingFileRefs.Count);
        int emptyFiles = r.Tables.SelectMany(t => t.MissingFileRefs)
                                 .Select(m => m.FileName)
                                 .Where(f => !string.IsNullOrWhiteSpace(f))
                                 .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (emptyFilled > 0)
            g.Add("파일 부재 → 빈 값 적재", emptyFilled.ToString(), "참고", true, false,
                  $"파일 {emptyFiles}종이 없어 그램·원음·영상 blob 이 빈 채로 들어갑니다(행은 적재). " +
                  "아직 못 받아온 파일이면 그대로 두고 나중에 전량 재구축하면 채워집니다. " +
                  "폐기된 자료라 행째로 빼야 한다면 아래 [📁 파일 부재 해결] 에서 지금 정하세요.");

        // 사람이 이미 판단한 것은 '고칠 것' 과 같은 칸에 세지 않는다.
        // [찾기:충돌해결] 정할 것이 남아 있으면 알린다 — 차단은 아니다(기본 '유지' 도 유효한 선택이다).
        int conflicts = r.Tables.Sum(t => t.Conflicts.Count);
        if (conflicts > 0)
            g.Add("멱등 충돌(값 다름)", conflicts.ToString(), "참고", true, false,
                  "타겟에 이미 있고 값이 다른 행입니다. 그대로 두면 <유지>(종전 동작)이고, " +
                  "소스에서 값을 바로잡았다면 아래 [♻ 멱등 충돌 해결] 에서 덮어쓰기를 고르세요.");

        int overwritten = r.Tables.Sum(t => t.Overwritten);
        if (overwritten > 0)
            g.Add("사용자 결정: 덮어쓰기", overwritten.ToString(), "참고", true, false,
                  "해결 창에서 정한 대로 기존 타겟 행을 갱신했습니다.");

        int userDiscard = SumSkips(r, SkipKind.ManualDiscard);
        if (userDiscard > 0)
            g.Add("사용자 결정: 버림", userDiscard.ToString(), "참고", true, false,
                  "해결 창에서 '버림' 으로 정한 행입니다 — 사고가 아니라 결정이라 차단하지 않습니다.");
    }

    /// <summary>G4 — 사유별 스킵(파일 부재 · FK 부모 · 부모ID 미상 · 타입 변환 · 미선언 FK).</summary>
    private static void AddG4SkipChecks(GateScore g, MigrationReport r)
    {
        int missing = SumSkips(r, SkipKind.MissingFile);
        g.Add("참조 파일 부재 스킵", missing.ToString(), "0", missing == 0, false,
              missing == 0 ? "" : "스니펫·영상 파일이 없어 그 행은 이관되지 않습니다. " +
                                  "지금 진행하면 나중에 파일을 구해 재실행해야 합니다(멱등이라 안전).");

        int fkMissing = SumSkips(r, SkipKind.FkParentMissing);
        g.Add("FK 부모 미이관 스킵", fkMissing.ToString(), "0", fkMissing == 0, false,
              fkMissing == 0 ? "" : "부모가 없어 자식이 빠집니다. 부모가 파일 부재로 스킵된 연쇄면 " +
                                    "파일 확보 후 재실행으로 채워지고, 소스 자체의 고아 FK 면 채울 수 없습니다.");

        // [NAIMS-ISSUE:REUSED-PARENT-NO-ID] 이건 소스 탓이 아니라 도구가 못 푼 것이다 → 차단.
        int pidUnknown = SumSkips(r, SkipKind.FkParentIdUnknown);
        g.Add("FK 부모ID 미상 스킵", pidUnknown.ToString(), "0", pidUnknown == 0, true,
              pidUnknown == 0 ? "" : "부모는 타겟에 있는데 RECORD_ID 를 되찾지 못해 자식이 빠집니다. " +
                                     "해당 부모 테이블에 DedupKeyColumns 를 지정하거나 ForceReimport 로 재구축하세요.");

        int cast = SumSkips(r, SkipKind.TypeCast);
        g.Add("타입 변환 실패 스킵", cast.ToString(), "0", cast == 0, true,
              cast == 0 ? "" : "Oracle 소스에서 자주 발생합니다 — 값 형식을 확인하세요.");

        int undecl = SumSkips(r, SkipKind.FkUndeclared);
        g.Add("미선언 FK 스킵", undecl.ToString(), "0", undecl == 0, true,
              undecl == 0 ? "" : "MigrationPlan.ForeignKeys 에 FK 선언을 추가해야 합니다.");
    }

    /// <summary>G4 — 멱등 위험(부분 누락 · dedup 비활성/대조 불가)과 기타 스킵.</summary>
    private static void AddG4IdempotencyChecks(GateScore g, MigrationReport r)
    {
        int pendingFrames = r.Tables.Sum(t => t.PendingFrameDuplicateCount);
        g.Add("프레임 중복 사용자 판정", pendingFrames.ToString(), "0", pendingFrames == 0, true,
            pendingFrames == 0 ? "" : "같은 특징값이어도 별개 기록일 수 있습니다. [프레임 중복 후보]에서 선택한 뒤 리허설을 다시 실행하세요.");
        int partial = r.Tables.Sum(t => t.PartialSkipWarnings);
        g.Add("부분 누락 의심", partial.ToString(), "0", partial == 0, true,
              partial == 0 ? "" : "부모단위 스킵이 자식 일부를 영구 누락시킬 수 있습니다 — ForceReimport 재구축을 검토하세요.");

        int dedupOff = r.Tables.Sum(t => t.DedupDisabledColumns);
        g.Add("dedup 비활성 컬럼", dedupOff.ToString(), "0", dedupOff == 0, true,
              dedupOff == 0 ? "" : "재실행 시 중복 INSERT 위험이 있습니다.");

        int dedupBad = r.Tables.Sum(t => t.DedupUnusableWarnings);
        g.Add("dedup 대조 불가", dedupBad.ToString(), "0", dedupBad == 0, false,
              dedupBad == 0 ? "" : "키 값이 비어 대조를 못 한 행이 있습니다 — 재실행 시 중복 가능.");

        int zero = SumSkips(r, SkipKind.FkZeroSentinel);
        int notnull = SumSkips(r, SkipKind.NotNull);
        int norule = SumSkips(r, SkipKind.NoRule) + SumSkips(r, SkipKind.RuleNotImplemented);
        if (zero > 0) g.Add("0 센티넬 스킵", zero.ToString(), "0", false, false,
                            "타겟 부모에 RECORD_ID=0 행이 없어 '참조 없음'을 표현할 수 없습니다.");
        if (notnull > 0) g.Add("NOT NULL 값없음 스킵", notnull.ToString(), "0", false, false);
        if (norule > 0) g.Add("규칙 없음/미구현 스킵", norule.ToString(), "0", false, false);
    }

    /// <summary>G4 — 스킵률 · 적재 예정 · 재사용 · 스킵 내역.</summary>
    private void AddG4VolumeChecks(GateScore g, MigrationReport r)
    {
        long srcTotal = r.Tables.Sum(t => (long)t.SourceRows);
        double skipRate = srcTotal > 0 ? (double)r.TotalSkipped / srcTotal : 0;
        g.Add("스킵률", $"{r.TotalSkipped:N0}/{srcTotal:N0} ({skipRate:P2})",
              $"≤ {_sopt.SkipRateWarnThreshold:P0}",
              skipRate <= _sopt.SkipRateWarnThreshold, false,
              "임계를 넘으면 사유별 내역을 확인한 뒤 승인하세요.");

        g.Add("적재 예정", $"{r.TotalInserted:N0}건", "> 0", r.TotalInserted > 0, false,
              r.TotalInserted == 0 ? "새로 넣을 것이 없습니다(이미 전부 이관됐거나 범위가 비어 있음)." : "");
        g.Add("재사용", $"{r.TotalReused:N0}건", "참고", true, false);

        var breakdown = r.Tables.Where(t => t.SkipReasons.Count > 0)
            .Select(t => $"{t.Source}[{t.SkipBreakdown}]");
        if (breakdown.Any())
            g.Add("스킵 내역", string.Join(" ", breakdown.Take(8)), "참고", true, false);
    }
}
