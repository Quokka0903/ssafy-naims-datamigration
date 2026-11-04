using System.IO;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>DB→DB 화면의 덤프 복구: 오프라인 Oracle .dmp → 대상 스키마 [찾기:덤프복구].</summary>
public sealed class DumpRestoreViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    /// <summary>이관 · 추출과 같은 관문 — 한 번에 하나만 돈다.</summary>
    private readonly RunGate _gate;
    private string _dumpPath = "";
    // 기존 화면 기본값을 그대로 옮겼다. ⚠ 저장소에 계정·비밀번호가 들어 있는 기본값이다(리허설 VM 용).
    private string _dbaConnect = "system/Naims12#2026@localhost:1522/NAIMS12";
    private string _sourceSchema = "";
    private string _targetSchema = "LEGACYNAIMS";
    private int _dumpKindIndex;
    private int _cleanModeIndex;
    private string _restoreStatus = "";

    /// <summary>복구 로그(화면 전용). 뷰가 주기적으로 꺼내 복구 로그창에 붙인다.</summary>
    public RunLogSink RestoreLog { get; } = new();

    public ICommand PickDumpCommand { get; }
    public ICommand PickDumpFolderCommand { get; }
    public ICommand DetectDumpKindCommand { get; }
    public ICommand RestoreDumpCommand { get; }

    /// <summary>덤프 파일 또는 테이블별 .DMP 가 든 폴더.</summary>
    public string DumpPath { get => _dumpPath; set => SetProperty(ref _dumpPath, value); }
    /// <summary>imp/impdp 에 넘길 DBA 접속(user/pwd@host:port/service).</summary>
    public string DbaConnect { get => _dbaConnect; set => SetProperty(ref _dbaConnect, value); }
    /// <summary>원본 스키마. 비우면 대상과 동일 가정.</summary>
    public string SourceSchema { get => _sourceSchema; set => SetProperty(ref _sourceSchema, value); }
    /// <summary>재적재 대상 스키마(우리 도구가 붙는 스키마).</summary>
    public string TargetSchema { get => _targetSchema; set => SetProperty(ref _targetSchema, value); }
    /// <summary>0 = 자동 판별, 1 = classic exp(imp), 2 = Data Pump(impdp).</summary>
    public int DumpKindIndex { get => _dumpKindIndex; set => SetProperty(ref _dumpKindIndex, value); }
    /// <summary>0 = 선정리 없음, 1 = TRUNCATE, 2 = DROP.</summary>
    public int CleanModeIndex { get => _cleanModeIndex; set => SetProperty(ref _cleanModeIndex, value); }
    public string RestoreStatus { get => _restoreStatus; private set => SetProperty(ref _restoreStatus, value); }

    /// <param name="dialogs">메시지 · 파일/폴더 고르기 창구.</param>
    /// <param name="gate">화면 공용 실행 관문.</param>
    public DumpRestoreViewModel(IDialogService dialogs, RunGate gate)
    {
        _dialogs = dialogs;
        _gate = gate;
        PickDumpCommand = new RelayCommand(PickDump);
        PickDumpFolderCommand = new RelayCommand(PickDumpFolder);
        DetectDumpKindCommand = new RelayCommand(DetectDumpKind);
        RestoreDumpCommand = new AsyncRelayCommand(RestoreDumpAsync, () => !_gate.IsBusy);
    }

    /// <summary>복구할 .dmp 파일을 고르고, 고르는 즉시 헤더로 종류를 판별해 상태줄에 표시한다.</summary>
    private void PickDump()
    {
        var dir = Path.GetDirectoryName(DumpPath.Trim()) ?? "";
        var file = _dialogs.PickOpenFile("복구할 Oracle 덤프(.dmp) 선택",
            "Oracle 덤프 (*.dmp)|*.dmp|모든 파일 (*.*)|*.*", Directory.Exists(dir) ? dir : null);
        if (file == null) return;
        DumpPath = file;
        RestoreStatus = "판별: " + DumpRestore.KindLabel(DumpRestore.DetectKind(file));
    }

    /// <summary>테이블별 .DMP 가 든 폴더를 골라 일괄 복구 대상으로 지정한다. 첫 .dmp 헤더로 종류를 판별한다.</summary>
    private void PickDumpFolder()
    {
        var cur = DumpPath.Trim();
        var start = Directory.Exists(cur) ? cur : (Path.GetDirectoryName(cur) ?? "");
        if (_dialogs.PickFolder("테이블별 .DMP 가 든 폴더 선택", start) is not { } folder) return;

        DumpPath = folder;
        var files = DumpRestore.ResolveDumpFiles(folder);
        if (files.Count == 0)
        {
            RestoreStatus = "폴더에 .dmp 가 없습니다.";
            return;
        }
        RestoreStatus = $"판별: {DumpRestore.KindLabel(DumpRestore.DetectKind(files[0]))}  ·  {files.Count}개 파일";
    }

    /// <summary>현재 지정된 덤프 파일의 종류를 헤더로 판별해 상태줄에 표시한다.</summary>
    private void DetectDumpKind()
    {
        var files = DumpRestore.ResolveDumpFiles(DumpPath.Trim());
        if (files.Count == 0)
        {
            RestoreStatus = "덤프 파일(또는 .dmp 폴더)을 먼저 지정하세요.";
            return;
        }
        var kind = DumpRestore.DetectKind(files[0]);
        var home = DumpRestore.FindOracleHome();
        RestoreStatus = $"판별: {DumpRestore.KindLabel(kind)}  ·  {files.Count}개 파일"
                      + (home != null ? "   ·   ORACLE_HOME ✓" : "   ·   ⚠ ORACLE_HOME 없음");
        RestoreLog.Line($"── 종류 판별: {DumpRestore.KindLabel(kind)}  ({files.Count}개 파일)");
        RestoreLog.Line(home != null ? "── ORACLE_HOME = " + home : "!! ORACLE_HOME 을 찾지 못했습니다.");
    }

    private RestoreCleanMode SelectedCleanMode() => CleanModeIndex switch
    {
        1 => RestoreCleanMode.TruncateTargetTables,
        2 => RestoreCleanMode.DropTargetTables,
        _ => RestoreCleanMode.None,
    };

    private OracleDumpKind ForcedDumpKind() => DumpKindIndex switch
    {
        1 => OracleDumpKind.ClassicExp,
        2 => OracleDumpKind.DataPump,
        _ => OracleDumpKind.Unknown,
    };

    /// <summary>
    /// 덤프 복구를 실행한다. 백그라운드에서 imp/impdp 를 대리 실행하고 출력을 복구 로그창에 흘린다.
    /// 다른 실행이 진행 중이면 무시한다(취소 지원).
    /// </summary>
    private async Task RestoreDumpAsync()
    {
        if (_gate.IsBusy) return;   // 이관/추출 등 다른 실행 중이면 무시

        var opt = new DumpRestoreOptions
        {
            DumpPath = DumpPath.Trim(),
            DbaConnect = DbaConnect.Trim(),
            SourceSchema = SourceSchema.Trim(),
            TargetSchema = string.IsNullOrWhiteSpace(TargetSchema) ? "LEGACYNAIMS" : TargetSchema.Trim(),
            ForcedKind = ForcedDumpKind(),
            CleanMode = SelectedCleanMode(),
        };

        var files = DumpRestore.ResolveDumpFiles(opt.DumpPath);
        if (files.Count == 0)
        {
            _dialogs.ShowWarning("복구할 .dmp 파일(또는 .dmp 가 든 폴더)을 먼저 지정하세요.", "덤프 복구");
            return;
        }
        if (!_dialogs.Confirm(RestoreConfirmText(opt, files), "덤프 복구 실행", warning: true)) return;

        if (_gate.Begin() is not { } cts) return;
        RestoreLog.Clear();
        RestoreStatus = "덤프 복구 중…";
        try
        {
            bool ok = await Task.Run(() => DumpRestore.RunAsync(opt, RestoreLog.Line, cts.Token));
            RestoreStatus = ok ? "복구 완료 — 로그 확인 후 [연결 시험]" : "복구 실패/경고 — 로그 확인";
            if (ok)
                _dialogs.ShowInfo("✅ 덤프 복구가 완료되었습니다(경고가 있을 수 있음 — 로그 확인).\n[연결 시험] → [Oracle 암호화 추출] → 시험 실행 순으로 진행하세요.",
                              "덤프 복구");
            else
                _dialogs.ShowWarning("⚠ 복구가 실패로 끝났습니다.\n복구 로그와 덤프 옆의 *_imp.log 를 확인하세요.", "덤프 복구");
        }
        catch (OperationCanceledException) { RestoreStatus = "중지됨"; RestoreLog.Line("── 사용자 중지 ──"); }
        catch (Exception ex) { RestoreStatus = "오류"; RestoreLog.Line("!! " + ex.Message); }
        finally
        {
            _gate.End();
        }
    }

    private static string RestoreConfirmText(DumpRestoreOptions opt, IReadOnlyList<string> files)
    {
        string cleanText = opt.CleanMode switch
        {
            RestoreCleanMode.DropTargetTables => $"⚠ 선정리: '{opt.TargetSchema}' 스키마의 기존 테이블을 DROP 후 복구(dropdb.txt 대응).",
            RestoreCleanMode.TruncateTargetTables => $"선정리: '{opt.TargetSchema}' 스키마의 기존 테이블을 TRUNCATE 후 복구.",
            _ => "선정리 없음(classic 은 append — 기존 데이터가 있으면 중복될 수 있음).",
        };
        return $"덤프를 '{opt.TargetSchema}' 스키마로 복구합니다.\n" +
               $"대상: {files.Count}개 파일" +
               (Directory.Exists(opt.DumpPath)
                   ? $" (폴더: {Path.GetFileName(opt.DumpPath.TrimEnd('\\'))})\n"
                   : $" ({Path.GetFileName(files[0])})\n") +
               $"{cleanText}\n\n계속할까요?";
    }
}
