using System.Text.RegularExpressions;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

// [찾기:게이트승인창]
/// <summary>
/// 리허설(Trial) 결과 검토와 실제 이관 승인. 대상 서버 · DB 를 문구에 그대로 보여 주고
/// 세 가지(대상 확인 · 결과 확인 · 승인자)를 모두 갖춰야 승인할 수 있게 한다.
/// 검토 전용(reviewOnly)이면 승인 입력을 감추고, 사람이 정할 것(고아 · 파일 부재 · 충돌) 버튼만 연다.
/// </summary>
public sealed class GateReviewViewModel : DialogViewModel
{
    private readonly GateScore _gate;
    private readonly DbToDbOptions _opt;
    private readonly string _sessionDir;
    private readonly MigrationReport? _report;
    private readonly IDialogService _dialogs;
    private readonly IResolveDialogs _resolve;
    private bool _confirmTarget;
    private bool _confirmResult;
    private bool _acceptBlocked;
    private string _approverName = "";
    private bool _frameReviewChanged;

    /// <param name="gate">G4 채점 결과.</param>
    /// <param name="opt">이관 옵션(대상 표기 · 재구축 여부).</param>
    /// <param name="sessionDir">세션 산출물 폴더.</param>
    /// <param name="report">리허설 보고서. 있으면 사람이 정할 것 버튼이 열린다.</param>
    /// <param name="reviewOnly">검토 전용(승인 입력 없음).</param>
    /// <param name="dialogs">메시지 · 폴더 열기 창구.</param>
    /// <param name="resolve">하위 해결 창 창구.</param>
    public GateReviewViewModel(GateScore gate, DbToDbOptions opt, string sessionDir, MigrationReport? report,
                               bool reviewOnly, IDialogService dialogs, IResolveDialogs resolve)
    {
        _gate = gate;
        _opt = opt;
        _sessionDir = sessionDir;
        _report = report;
        _dialogs = dialogs;
        _resolve = resolve;
        IsReviewOnly = reviewOnly;
        HasBlocking = gate.Blocked > 0;

        WindowTitle = reviewOnly
            ? "🔍 리허설(Trial) 결과 검토 — 실제 이관은 아직 하지 않습니다"
            : "⚠ 실제 이관 승인 — 리허설(Trial) 결과 검토";
        Header = gate.Pass
            ? $"✅ 리허설 통과 — 차단 0 / 경고 {gate.Warnings}"
            : $"❌ 차단 {gate.Blocked}건 / 경고 {gate.Warnings}건 — 해소 전 진행을 권하지 않습니다";
        TargetText = "적재 대상(타겟) : " + Describe(opt.TargetConnStr);
        SourceText = "읽는 곳(소스)   : " +
            $"[{DbProvider.DisplayName(opt.SourceKind)} · {DbProvider.ModeName(opt.SourceMode)}] " +
            Describe(opt.SourceConnStr);
        (ConfirmTargetText, RebuildWarnText) = BuildTargetTexts(opt);
        Hint = HasBlocking ? "차단 항목이 있어 추가 확인이 필요합니다." : "세 항목을 모두 확인하면 승인 버튼이 열립니다.";
        ReviewHint = !reviewOnly ? ""
            : gate.Pass
                ? "리허설 결과입니다. 타겟에는 아무것도 반영되지 않았습니다(Trial 은 INSERT 후 롤백). "
                  + "실제 이관은 창을 닫고 작업 화면의 [승인 후 실제 이관] 에서 진행합니다."
                : "차단 항목이 있습니다. 해소한 뒤 리허설을 다시 실행하세요 — "
                  + "타겟에는 아무것도 반영되지 않았습니다.";
        CloseLabel = reviewOnly ? "닫기" : "취소";
        (OrphanCount, MissingFileCount, ConflictCount) = CountDecisions(report);

        ApproveCommand = new RelayCommand(Approve, () => CanApprove);
        CancelCommand = new RelayCommand(() => Close(false));
        OpenFolderCommand = new RelayCommand(() => _dialogs.OpenFolder(_sessionDir, "세션 폴더"));
        ResolveOrphansCommand = new RelayCommand(ResolveOrphans);
        ResolveMissingFilesCommand = new RelayCommand(ResolveMissingFiles);
        ResolveConflictsCommand = new RelayCommand(ResolveConflicts);
        ResolveFrameDuplicatesCommand = new RelayCommand(ResolveFrameDuplicates);
        if (PendingFrameCount > 0) Hint = $"프레임 중복 후보 {PendingFrameCount}행을 먼저 판정하고 리허설을 다시 실행하세요.";
    }

    public string WindowTitle { get; }
    public string Header { get; }
    public string TargetText { get; }
    public string SourceText { get; }
    public string ConfirmTargetText { get; }
    /// <summary>전량 재구축 경고 문구. 재구축이 아니면 빈 문자열.</summary>
    public string RebuildWarnText { get; }
    public bool IsRebuild => RebuildWarnText.Length > 0;
    public IReadOnlyList<GateCheck> Checks => _gate.Checks;
    public bool HasBlocking { get; }
    public string Hint { get; private set; }
    public bool IsReviewOnly { get; }
    public bool ShowApproval => !IsReviewOnly;
    public string ReviewHint { get; }
    public string CloseLabel { get; }

    public int OrphanCount { get; }
    public int MissingFileCount { get; }
    public int ConflictCount { get; }
    public string OrphansLabel => $"🔗 고아 레코드 해결 ({OrphanCount})";
    public string MissingFilesLabel => $"📁 파일 부재 해결 ({MissingFileCount})";
    public string ConflictsLabel => $"♻ 멱등 충돌 해결 ({ConflictCount})";
    public bool ShowOrphans => OrphanCount > 0;
    public bool ShowMissingFiles => MissingFileCount > 0;
    public bool ShowConflicts => ConflictCount > 0;
    public int FrameCandidateCount => _report?.Tables.Sum(t => t.FrameDuplicateCandidates.Count) ?? 0;
    public int PendingFrameCount => _report?.Tables.Sum(t => FrameDuplicateReview.PendingCount(t.FrameDuplicateCandidates, _opt.FrameDuplicateDecisions)) ?? 0;
    public bool ShowFrameDuplicates => FrameCandidateCount > 0;
    public string FrameDuplicatesLabel => $"프레임 중복 후보 ({PendingFrameCount}/{FrameCandidateCount} 미결)";

    public bool ConfirmTarget { get => _confirmTarget; set => SetProperty(ref _confirmTarget, value); }
    public bool ConfirmResult { get => _confirmResult; set => SetProperty(ref _confirmResult, value); }
    public bool AcceptBlocked { get => _acceptBlocked; set => SetProperty(ref _acceptBlocked, value); }
    public string ApproverName { get => _approverName; set => SetProperty(ref _approverName, value ?? ""); }

    /// <summary>세 항목(+ 차단이 있으면 차단 수용)을 모두 갖췄는지.</summary>
    public bool CanApprove =>
        ConfirmTarget && ConfirmResult && ApproverName.Trim().Length > 0 && (!HasBlocking || AcceptBlocked)
        && PendingFrameCount == 0 && !_frameReviewChanged;

    /// <summary>승인자. 승인하지 않았으면 null.</summary>
    public string? Approver { get; private set; }

    public ICommand ApproveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ResolveOrphansCommand { get; }
    public ICommand ResolveMissingFilesCommand { get; }
    public ICommand ResolveConflictsCommand { get; }
    public ICommand ResolveFrameDuplicatesCommand { get; }

    /// <summary>
    /// [NAIMS-ISSUE:REBUILD-VS-KEY] 전량 재구축은 "넣기 전에 지우는" 작업이다.
    ///   승인 창에서 이 사실이 눈에 띄지 않으면, 사람은 자기가 무엇을 승인하는지 모른 채 누른다.
    ///   대상 서버·DB 를 문구에 그대로 박아 둔다 — 시험기와 실운영을 눈으로 구분하게.
    /// </summary>
    private static (string Confirm, string RebuildWarn) BuildTargetTexts(DbToDbOptions opt)
    {
        if (!opt.RebuildTargets)
            return ($" 적재 대상이 {ServerOf(opt.TargetConnStr)} 인 것을 확인했습니다. " +
                    "(시험기/실운영을 반드시 구분하세요)", "");

        string warn =
            $"⚠ 전량 재구축 모드입니다. 승인하면 {ServerOf(opt.TargetConnStr)} 의 " +
            $"[{DbOf(opt.TargetConnStr)}] 에서 이관 대상 STD_* 테이블의 " +
            "기존 행을 모두 삭제한 뒤 처음부터 적재합니다.\n" +
            "이관 계획 밖의 테이블은 삭제하지 않으며, 삭제와 적재는 하나의 트랜잭션이라 " +
            "도중 실패 시 전부 되돌아갑니다.";
        string confirm =
            $" {ServerOf(opt.TargetConnStr)} / [{DbOf(opt.TargetConnStr)}] 의 기존 STD_* 데이터를 " +
            "삭제하고 재구축하는 것에 동의합니다. (시험기/실운영을 반드시 구분하세요)";
        return (confirm, warn);
    }

    /// <summary>
    /// 사람이 정할 것의 건수.
    /// [찾기:파일부재해결] 파일 부재도 <사람이 판단할 것> 이다 — 리허설 자리에서 정하게 한다.
    /// [찾기:충돌해결] 멱등 재실행에서 값이 달라지는 행 — 실제 이관 전에 정해야 한다.
    /// </summary>
    private static (int Orphans, int MissingFiles, int Conflicts) CountDecisions(MigrationReport? report)
    {
        int orphans = report?.Tables.Sum(t => t.UnresolvedFks.Count) ?? 0;
        int missing = report?.Tables
            .SelectMany(t => t.MissingFileRefs)
            .Select(m => m.FileName)
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
        int conflicts = report?.Tables.Sum(t => t.Conflicts.Count) ?? 0;
        return (orphans, missing, conflicts);
    }

    private void Approve()
    {
        if (!CanApprove)
        {
            _dialogs.ShowWarning("승인 조건을 먼저 확인하세요. 미결 프레임 후보가 있거나 선택이 바뀌면 판정 후 리허설을 다시 실행해야 합니다.", "실제 이관 승인");
            return;
        }
        var blocked = _gate.Checks.Where(c => !c.Pass && c.Blocking).Select(c => c.Name).ToList();
        var msg = "실제 이관을 시작합니다.\n\n" +
                  TargetText + "\n\n" +
                  (blocked.Count > 0
                      ? "⚠ 차단 항목: " + string.Join(", ", blocked) + "\n\n"
                      : "") +
                  "Commit 직전에 소스 지문을 다시 대조하며, 변경이 감지되면 자동으로 중단됩니다.\n\n계속할까요?";
        if (!_dialogs.ConfirmOkCancel(msg, "최종 확인")) return;

        Approver = ApproverName.Trim();
        Close(true);
    }

    // [찾기:고아해결]
    private void ResolveOrphans()
    {
        if (_report == null) return;
        var result = _resolve.ResolveOrphans(_report, _opt);
        if (result == null) return;

        int keep = result.Count(kv => kv.Value > 0);
        _dialogs.ShowInfo($"저장했습니다 — 연결 {keep}건 / 버림 {result.Count - keep}건.\n\n" +
                      "이 결정은 다음 리허설부터 반영됩니다. 창을 닫고 [▶ 리허설 전체 실행] 을 다시 눌러 주세요.",
                      "고아 레코드 해결");
    }

    private void ResolveMissingFiles()
    {
        if (_report == null) return;
        var result = _resolve.ResolveMissingFiles(_report);
        if (result == null) return;

        int discard = result.Count(kv => kv.Value.Action == DbToDbOptions.MissingFileDecision.Discard);
        int sub = result.Count(kv => kv.Value.Action == DbToDbOptions.MissingFileDecision.Substitute);
        _dialogs.ShowInfo($"저장했습니다 — 행 버림 {discard}종 / 다른 파일 지정 {sub}종.\n" +
                      "(나머지는 종전대로 빈 값으로 적재합니다.)\n\n" +
                      "이 결정은 다음 리허설부터 반영됩니다. 창을 닫고 [▶ 리허설 전체 실행] 을 다시 눌러 주세요.",
                      "파일 부재 해결");
    }

    // [찾기:충돌해결]
    private void ResolveFrameDuplicates()
    {
        if (_report == null) return;
        var result = _resolve.ResolveFrameDuplicates(_report);
        if (result == null) return;
        _frameReviewChanged = true;
        Hint = "프레임 선택이 바뀌었습니다. 리허설을 다시 실행해 결과를 확인하세요.";
        OnPropertyChanged(nameof(Hint)); OnPropertyChanged(nameof(CanApprove));
        CommandManager.InvalidateRequerySuggested();
        int pending = _report.Tables.Sum(t => FrameDuplicateReview.PendingCount(t.FrameDuplicateCandidates, result));
        _dialogs.ShowInfo($"선택을 저장했습니다. 미결 {pending}행입니다.\n창을 닫고 리허설을 다시 실행하세요. 이번 검토 결과로는 바로 승인하지 않습니다.", "프레임 중복 후보");
    }

    private void ResolveConflicts()
    {
        if (_report == null) return;
        var result = _resolve.ResolveConflicts(_report);
        if (result == null) return;

        int ow = result.Count(kv => kv.Value.Action == DbToDbOptions.ConflictDecision.Overwrite);
        int nv = result.Count(kv => kv.Value.Action == DbToDbOptions.ConflictDecision.NewValue);
        _dialogs.ShowInfo($"저장했습니다 — 덮어쓰기 {ow}건 / 새 값 {nv}건.\n(나머지는 종전대로 유지합니다.)\n\n" +
                      "이 결정은 다음 실행부터 반영됩니다. 창을 닫고 [▶ 리허설 전체 실행] 을 다시 눌러 확인하세요.",
                      "멱등 충돌 해결");
    }

    private static string DbOf(string conn)
    {
        foreach (var part in (conn ?? "").Split(';'))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            var k = kv[0].Trim().ToLowerInvariant();
            if (k is "database" or "initial catalog") return kv[1].Trim();
        }
        return "(미지정)";
    }

    private static string Describe(string conn)
    {
        if (string.IsNullOrWhiteSpace(conn)) return "(미지정)";
        var masked = Regex.Replace(conn, @"(?i)\b(password|pwd)\s*=\s*[^;]*", "$1=***");
        return masked.Length > 200 ? masked[..200] + "…" : masked;
    }

    private static string ServerOf(string conn)
    {
        var server = Regex.Match(conn, @"(?i)\b(?:server|data source)\s*=\s*([^;]+)").Groups[1].Value.Trim();
        var db = Regex.Match(conn, @"(?i)\b(?:database|initial catalog)\s*=\s*([^;]+)").Groups[1].Value.Trim();
        if (server.Length == 0 && db.Length == 0)
        {
            var dsn = Regex.Match(conn, @"(?i)\bDSN\s*=\s*([^;]+)").Groups[1].Value.Trim();
            return dsn.Length > 0 ? $"DSN={dsn}" : "(확인 불가)";
        }
        return server + (db.Length > 0 ? " / " + db : "");
    }
}
