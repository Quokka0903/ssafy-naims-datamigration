using System.IO;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>DB→DB 화면의 실행 쪽: 환경 점검 · 암호화 추출 · DryRun/Trial/Commit · 세션(리허설 → 승인 → 커밋) · 자동 준비.</summary>
public sealed partial class DbToDbViewModel
{
    /// <summary>실행 관문(점검 · 추출 · 이관 · 세션 · 덤프 복구가 한 번에 하나만 돈다).</summary>
    private readonly RunGate _gate = new();
    /// <summary>진행 중인 세션. 리허설이 끝나면 승인 후 커밋에 그대로 재사용한다.</summary>
    private MigrationSession? _session;
    private bool _autoStarted;
    private string _runStatus = "";
    private string _stepText = "① 연결   ②매핑   ③DryRun   ④Trial   ⑤게이트   ⑥커밋   ⑦검증      — 대기";
    private bool _skipDryRun;
    private bool _verifyRerun;

    /// <summary>실행 로그(파일 + 화면 큐). 뷰가 주기적으로 꺼내 로그창에 붙인다.</summary>
    public RunLogSink RunLog { get; } = new();

    public ICommand PreflightCommand { get; private set; } = null!;
    public ICommand OracleCryptoCommand { get; private set; } = null!;
    public ICommand DryRunCommand { get; private set; } = null!;
    public ICommand TrialCommand { get; private set; } = null!;
    public ICommand CommitCommand { get; private set; } = null!;
    public ICommand StopCommand { get; private set; } = null!;
    public ICommand RehearsalCommand { get; private set; } = null!;
    public ICommand CommitSessionCommand { get; private set; } = null!;
    public ICommand OpenSessionFolderCommand { get; private set; } = null!;

    /// <summary>무언가 실행 중인지(실행 계열 버튼을 잠그고 중지만 연다).</summary>
    public bool IsBusy => _gate.IsBusy;

    public string RunStatus { get => _runStatus; private set => SetProperty(ref _runStatus, value); }
    public string StepText { get => _stepText; private set => SetProperty(ref _stepText, value); }

    /// <summary>세션에서 DryRun 생략(Trial 이 읽기 경로를 포함하므로 시간을 줄일 때).</summary>
    public bool SkipDryRun { get => _skipDryRun; set => SetProperty(ref _skipDryRun, value); }

    /// <summary>커밋 후 Trial 을 한 번 더 돌려 '적재 0 / 재사용 전량'인지 확인.</summary>
    public bool VerifyRerun { get => _verifyRerun; set => SetProperty(ref _verifyRerun, value); }

    private void InitRunCommands()
    {
        PreflightCommand = new AsyncRelayCommand(PreflightAsync, () => !IsBusy);
        OracleCryptoCommand = new AsyncRelayCommand(OracleCryptoAsync, () => !IsBusy && UseDecryption);
        DryRunCommand = new AsyncRelayCommand(() => RunMigrationAsync(RunMode.DryRun), () => !IsBusy);
        TrialCommand = new AsyncRelayCommand(TrialAsync, () => !IsBusy);
        CommitCommand = new AsyncRelayCommand(CommitAsync, () => !IsBusy);
        StopCommand = new RelayCommand(_gate.Stop, () => IsBusy);
        _gate.Changed += (_, _) => OnPropertyChanged(nameof(IsBusy));
        RehearsalCommand = new AsyncRelayCommand(RehearsalAsync, () => !IsBusy);
        CommitSessionCommand = new AsyncRelayCommand(CommitSessionAsync,
            () => !IsBusy && _session is { RehearsalComplete: true });
        OpenSessionFolderCommand = new RelayCommand(OpenSessionFolder);
    }

    /// <summary>현재 세션(없으면 logs) 폴더를 탐색기로 연다.</summary>
    private void OpenSessionFolder()
    {
        var dir = _session?.Dir ?? RunLogSink.LogDir;
        try { Directory.CreateDirectory(dir); }
        catch (Exception ex)
        {
            _dialogs.ShowWarning("폴더를 열 수 없습니다: " + ex.Message, "세션 폴더");
            return;
        }
        _dialogs.OpenFolder(dir, "세션 폴더");
    }

    /// <summary>
    /// 환경 점검(Preflight). 백그라운드에서 <see cref="DbToDbPreflight"/>를 돌려
    /// 전체/부분 이관 가능 여부를 상태줄에 표시한다. (DB 접근 · 파일 로그 · 취소 지원)
    /// </summary>
    private async Task PreflightAsync()
    {
        if (BuildOptions(RunMode.DryRun) is not { } opt) return;   // 행수 입력 오류 — 경고 후 중단
        if (_gate.Begin() is not { } cts) return;
        RunLog.Clear();
        RunLog.StartFile("환경 점검");
        RunStatus = "환경 점검 중…";
        try
        {
            var pf = new DbToDbPreflight(opt, RunLog.Line);
            var rep = await Task.Run(() => pf.RunAsync(cts.Token));
            RunStatus = rep.FullyReady ? "점검 완료 — 전체 이관 준비 완료"
                                       : "점검 완료 — 부분 이관 가능 (로그 확인)";
        }
        catch (OperationCanceledException) { RunStatus = "중지됨"; }
        catch (Exception ex) { RunStatus = "오류"; RunLog.Line("!! " + ex.Message); }
        finally
        {
            _gate.End();
            RunLog.EndFile("preflight");
        }
    }

    /// <summary>
    /// 현장 Oracle 접속 시: CLASSES/VESSEL 이름(RAW) 복호화 함수/식을 찾아 세션에 적용한다.
    /// 성공하면 이후 Trial/Commit 에서 Oracle 이름이 평문으로 이관된다.
    /// </summary>
    private async Task OracleCryptoAsync()
    {
        if (BuildOptions(RunMode.DryRun) is not { } opt) return;   // 행수 입력 오류 — 경고 후 중단
        if (opt.SourceKind != DbProviderKind.Oracle)
        {
            _dialogs.ShowInfo(
                "소스 종류를 Oracle 로 선택한 뒤 사용하세요.\n" +
                "(CLASSES/VESSEL 이름 RAW 복호화는 Oracle 소스에만 해당)",
                "Oracle 암호화 추출");
            return;
        }
        if (_gate.Begin() is not { } cts) return;
        RunLog.Clear();
        RunLog.StartFile("Oracle 암호화 추출");
        RunStatus = "Oracle 암호화 추출 중…";
        try
        {
            bool ok = await Task.Run(() =>
                CryptoContext.DiscoverOracleCryptoAsync(opt.SourceConnStr, opt.SourceMode, RunLog.Line, cts.Token));
            RunStatus = ok ? "암호화 추출 성공 — 이관에 적용됨" : "암호화 추출 실패 (로그 확인)";
            await EnsureViewCryptoAsync();
            UpdateCryptoRuleInfo();
            if (ok)
                _dialogs.ShowInfo("✅ 복호화 식을 찾아 적용했습니다.\n이제 Oracle 소스로 CLASSES/VESSEL 이름이 평문으로 이관됩니다.\n(환경 점검·시험 실행으로 확인하세요)",
                              "Oracle 암호화 추출");
            else
                _dialogs.ShowWarning("❌ 자동 추출에 실패했습니다.\n로그의 함수 소스 덤프를 확인하고, 필요하면 복호화 식을 수동 지정해야 합니다.",
                              "Oracle 암호화 추출");
        }
        catch (OperationCanceledException) { RunStatus = "중지됨"; }
        catch (Exception ex) { RunStatus = "오류"; RunLog.Line("!! " + ex.Message); }
        finally
        {
            _gate.End();
            RunLog.EndFile("oracle_crypto");
        }
    }

    /// <summary>시험 실행: 확인 후 실제 INSERT를 트랜잭션 안에서 수행하고 끝에 롤백한다.</summary>
    private async Task TrialAsync()
    {
        if (!_dialogs.Confirm(
                "실제 INSERT 를 트랜잭션 안에서 실행한 뒤 마지막에 롤백합니다.\n" +
                "타겟에 영구 반영되지 않으며, 실 INSERT 경로(제약·형변환·IDENTITY)를 안전하게 검증합니다.\n\n계속할까요?",
                "시험 실행 (트랜잭션 롤백)")) return;
        await RunMigrationAsync(RunMode.Trial);
    }

    /// <summary>실제 이관: 경고 확인 후 NAIMS2에 INSERT하고 커밋한다(되돌릴 수 없음).</summary>
    private async Task CommitAsync()
    {
        if (!_dialogs.Confirm(
                "실제로 NAIMS2 에 INSERT 하고 커밋합니다. 되돌릴 수 없습니다.\n\n" +
                "미리보기(DryRun)·시험 실행(Trial)으로 먼저 확인하셨습니까? 계속하시겠습니까?",
                "실제 이관 실행 (커밋)", warning: true)) return;
        await RunMigrationAsync(RunMode.Commit);
    }

    /// <summary>
    /// DryRun/Trial/Commit 공통 실행. 백그라운드에서 <see cref="DbToDbExecutor"/>를 돌리고
    /// 결과(적재/재사용/건너뜀/오류)를 상태줄에 요약한다. Commit 만 타겟에 영구 반영된다.
    /// </summary>
    private async Task RunMigrationAsync(RunMode mode)
    {
        if (IsBusy) return;   // 이미 실행 중
        if (BuildOptions(mode) is not { } opt) return;   // 행수 입력 오류 — 경고 후 중단
        if (_gate.Begin() is not { } cts) return;
        var text = RunTexts.Of(mode);
        RunLog.Clear();
        RunLog.StartFile(text.LogTitle);
        RunStatus = text.Running;

        var exec = new DbToDbExecutor(opt, RunLog.Line);
        try
        {
            var rep = await Task.Run(() => exec.RunAsync(cts.Token));
            RunStatus = $"{text.Done} — 적재 {rep.TotalInserted} / 재사용 {rep.TotalReused} / 건너뜀 {rep.TotalSkipped} / 오류 {rep.TotalErrors}";

            // [찾기:이관결과창] 실제 이관(커밋) 성공 시 테이블별 매핑표 결과 창을 띄운다.
            if (mode == RunMode.Commit) _windows.ShowResult(rep, opt);
        }
        catch (OperationCanceledException)
        {
            RunStatus = "중지됨";
            RunLog.Line("── 사용자 중지 ──");
        }
        catch (Exception ex)
        {
            RunStatus = "오류";
            RunLog.Line("!! " + ex.Message);
        }
        finally
        {
            _gate.End();
            RunLog.EndFile(text.FileTag);
        }
    }

    // [찾기:자동스캔]
    /// <summary>
    /// 작업 화면 진입 직후 이 탭을 준비 상태로 만든다.
    ///   · CLASSIFICATION 루트 접근성 재점검
    ///   · Oracle 이름컬럼 복호화 식 자동 추출 (Oracle + 복호화 사용 시)
    ///   · CLASS(함정급) 목록 자동 조회 — 부분 이관 범위를 바로 고를 수 있게
    ///   · 테이블별 소스/타겟 행수 자동 조회
    /// 전부 백그라운드·비모달이며 실패해도 화면을 막지 않는다(각 버튼으로 재시도 가능).
    /// </summary>
    public async Task AutoStartAsync()
    {
        if (_autoStarted) return;
        _autoStarted = true;

        SyncFromSession();
        Tables.ProbeRoot();

        // 복호화 식 추출 → 이름 컬럼이 평문으로 읽히는 전제를 먼저 만든다.
        try { await AutoDiscoverCryptoAsync(); } catch { /* 버튼으로 다시 돌릴 수 있다 */ }

        // CLASS 목록 → 범위 선택 UI 가 곧바로 쓸 수 있는 상태가 된다.
        try { await LoadClassListAsync(); } catch { /* 버튼으로 다시 돌릴 수 있다 */ }

        try { await Tables.LoadCountsAsync(); }
        catch { /* 자동 조회 실패는 [📊 전체 카운트 조회] 로 다시 시도할 수 있다 */ }
    }

    // [찾기:자동복호추출]
    /// <summary>
    /// Oracle 소스일 때 이름컬럼 복호화 식을 자동으로 찾아 적용한다(모달 없이 로그로만 보고).
    /// 수동 [🔐 Oracle 암호화 추출] 과 같은 경로이며, 실패해도 조용히 넘어간다.
    /// </summary>
    private async Task AutoDiscoverCryptoAsync()
    {
        if (SourceKind != DbProviderKind.Oracle) return;
        if (!UseDecryption) return;
        if (string.IsNullOrWhiteSpace(SrcConn)) return;

        RunStatus = "복호화 식 자동 추출 중…";
        bool ok = await Task.Run(() =>
            CryptoContext.DiscoverOracleCryptoAsync(SrcConn, SourceMode, RunLog.Line, default));
        await EnsureViewCryptoAsync();
        UpdateCryptoRuleInfo();
        RunStatus = ok ? "복호화 식 적용됨 (자동)" : "복호화 식 자동 추출 실패 — [🔐 Oracle 암호화 추출] 로 재시도";
    }

    // ══════════ [찾기:원버튼] 세션 실행 — 리허설(①~④) → 승인 → 실제 이관(⑤~⑥) ══════════

    private SessionOptions CurrentSessionOptions() => new()
    {
        RunDryRun = !SkipDryRun,
        VerifyIdempotencyByRerun = VerifyRerun,
    };

    /// <summary>스텝바에 현재 단계를 표시한다.</summary>
    private void SetStep(Stage? stage, string message)
    {
        string[] names = { "①연결", "②매핑", "③DryRun", "④Trial", "⑤게이트", "⑥커밋", "⑦검증" };
        int idx = stage switch
        {
            Stage.Connect => 0, Stage.Mapping => 1, Stage.DryRun => 2, Stage.Trial => 3,
            Stage.Gate => 4, Stage.Commit => 5, Stage.Verify => 6, _ => -1,
        };
        var parts = names.Select((n, i) => i == idx ? $"【{n}】" : $" {n} ");
        StepText = string.Join("  ", parts) + "   — " + message;
    }

    /// <summary>
    /// 리허설 전체 실행: 연결 점검 → 매핑 리스트 → DryRun → Trial → 게이트 채점까지 무인 수행한다.
    /// 타겟에 영구 반영되지 않는다(Trial 은 INSERT 후 롤백). 통과하면 [실제 이관] 버튼이 열린다.
    /// </summary>
    private async Task RehearsalAsync()
    {
        if (BuildOptions(RunMode.Trial) is not { } opt) return;
        if (_gate.Begin() is not { } cts) return;
        RunLog.Clear();
        RunLog.StartFile("세션 리허설(①~④)");

        _session = new MigrationSession(opt, CurrentSessionOptions(), RunLog.Line);
        var session = _session;
        var progress = new Progress<StageProgress>(p => SetStep(p.Stage, p.Message));

        try
        {
            RunStatus = "리허설 실행 중…";
            bool pass = await Task.Run(() => session.RunRehearsalAsync(progress, cts.Token));
            ReportRehearsal(session, opt, pass);
        }
        catch (OperationCanceledException)
        {
            RunStatus = "중지됨";
            SetStep(null, "중지됨");
            RunLog.Line("── 사용자 중지 ──");
        }
        catch (Exception ex)
        {
            RunStatus = "리허설 오류";
            SetStep(null, "오류");
            RunLog.Line("!! " + ExceptionText.Describe(ex));
            _dialogs.ShowError(ExceptionText.Describe(ex), "리허설 오류");
        }
        finally
        {
            _gate.End();
            RunLog.EndFile("rehearsal");
        }
    }

    private void ReportRehearsal(MigrationSession session, DbToDbOptions opt, bool pass)
    {
        var trial = session.TrialReport;
        RunStatus = pass ? "리허설 통과 — 승인 대기" : "리허설 차단";
        SetStep(Stage.Gate, pass
            ? "게이트 통과 — [승인 후 실제 이관] 진행 가능"
            : "게이트 차단 — 아래 로그의 차단 항목 확인");

        // 게이트까지 도달했으면(통과 여부와 무관하게) 채점표를 보여준다.
        // 검토 전용으로 연다 — 승인은 [승인 후 실제 이관] 버튼에서 한 번만 받는다.
        if (session.RehearsalComplete && session.G4 is { } g4)
            _windows.ReviewGate(g4, opt, session.Dir, session.TrialReport);
        else
            _dialogs.ShowWarning(
                "리허설이 게이트 이전 단계에서 중단되었습니다.\n\n진행 로그와 세션 폴더의 산출물을 확인하세요.\n\n"
                + session.Dir,
                "리허설 중단");

        if (trial != null)
            RunLog.Line($"[리허설 요약] 적재예정 {trial.TotalInserted} / 재사용 {trial.TotalReused} / " +
                        $"건너뜀 {trial.TotalSkipped} / 오류 {trial.TotalErrors}");
    }

    /// <summary>
    /// 승인 창에서 타겟 확인·승인자 입력을 받은 뒤 실제 이관(커밋)과 사후 검증·레코드 매핑까지 수행한다.
    /// Commit 직전 소스 지문을 재대조해 Trial 이후 소스가 바뀌었으면 자동으로 중단된다.
    /// </summary>
    private async Task CommitSessionAsync()
    {
        if (IsBusy) return;
        if (_session is not { RehearsalComplete: true } s || s.G4 is not { } g4)
        {
            _dialogs.ShowWarning("먼저 [리허설 전체 실행]을 완료하세요.\n\n실제 이관은 Trial 결과를 근거로만 진행합니다.",
                          "실제 이관");
            return;
        }
        if (BuildOptions(RunMode.Commit) is not { } opt) return;

        // 승인 창은 지금 화면의 타겟을 보여 주지만 Commit 은 리허설 때 고정된 타겟으로 실행된다.
        // 둘이 다르면 사람이 승인한 DB 와 실제로 쓰이는 DB 가 갈리므로 여기서 막는다.
        if (!DbToDbOptions.SameTarget(s.TargetConnStr, opt.TargetConnStr))
        {
            _dialogs.ShowWarning(
                $"리허설을 돌린 타겟 [{DbToDbOptions.ServerNameOf(s.TargetConnStr)} / {DbToDbOptions.DatabaseOf(s.TargetConnStr)}] 과\n" +
                $"지금 지정된 타겟 [{DbToDbOptions.ServerNameOf(opt.TargetConnStr)} / {DbToDbOptions.DatabaseOf(opt.TargetConnStr)}] 이 다릅니다.\n\n" +
                "승인한 곳과 실제로 쓰이는 곳이 갈리지 않도록 중단합니다. 타겟을 바꿨다면 리허설을 다시 실행한 뒤 승인하세요.",
                "실제 이관");
            return;
        }

        var approver = _windows.ApproveGate(g4, opt, s.Dir, s.TrialReport);
        if (string.IsNullOrWhiteSpace(approver)) return;

        if (_gate.Begin() is not { } cts) return;
        RunLog.StartFile("세션 실제 이관(⑤~⑥)");

        var progress = new Progress<StageProgress>(p => SetStep(p.Stage, p.Message));
        try
        {
            RunStatus = "실제 이관 실행 중…";
            bool ok = await Task.Run(() => s.RunCommitAsync(approver, progress, cts.Token));
            if (ok) ReportCommit(s, opt);
            else
            {
                RunStatus = "커밋 중단";
                SetStep(Stage.Commit, "중단 — 소스 변경 감지 또는 전제 미충족");
                _dialogs.ShowWarning("커밋이 중단되었습니다.\n\nTrial 이후 소스가 변경되었을 수 있습니다.\n" +
                              "리허설을 다시 실행한 뒤 진행하세요.", "커밋 중단");
            }
        }
        catch (OperationCanceledException)
        {
            RunStatus = "중지됨";
            RunLog.Line("── 사용자 중지 ──");
        }
        catch (Exception ex)
        {
            RunStatus = "이관 오류";
            RunLog.Line("!! " + ExceptionText.Describe(ex));
            _dialogs.ShowError(ExceptionText.Describe(ex), "이관 오류");
        }
        finally
        {
            _gate.End();
            RunLog.EndFile("commit");
        }
    }

    private void ReportCommit(MigrationSession s, DbToDbOptions opt)
    {
        var rep = s.CommitReport!;
        RunStatus = $"이관 완료 — 적재 {rep.TotalInserted} / 재사용 {rep.TotalReused} / " +
                    $"건너뜀 {rep.TotalSkipped} / 오류 {rep.TotalErrors}";
        SetStep(Stage.Verify, "완료 — 세션 폴더에 산출물 기록됨");

        _windows.ShowResult(rep, opt);

        _dialogs.ShowInfo(
            $"이관과 사후 검증이 끝났습니다.\n\n" +
            $"적재 {rep.TotalInserted:N0} / 재사용 {rep.TotalReused:N0} / 건너뜀 {rep.TotalSkipped:N0}\n\n" +
            $"산출물 폴더:\n{s.Dir}\n\n" +
            "· 02_mapping_schema.tsv  (사전 컬럼 매핑)\n" +
            "· 06_mapping_records.tsv (사후 레코드 매핑)\n" +
            "· 00_summary.txt         (게이트·검증 종합)",
            "이관 완료");
    }
}
