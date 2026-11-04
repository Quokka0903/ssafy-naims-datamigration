using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Infrastructure.Mvvm;

namespace RawCollectMigrator.Features.DbToDb.ViewModels;

/// <summary>
/// DB→DB 이관 화면. 접속 확인 · 실행 옵션 · 이관 범위(CLASS) · 실행/세션 · 덤프 복구 · 테이블 열람을 맡는다.
/// 관심사별로 partial 파일을 나눴다: 본체(접속 · 옵션 · 범위) / Run(실행 · 세션) / Restore(덤프 복구) / Tables(테이블 열람).
///
/// [찾기:접속설정] 접속 정보의 단일 원본은 AppSession(시작 화면에서 설정)이다.
///   예전에는 이 화면의 라디오/콤보/텍스트박스가 원본이라 탭마다 값이 갈렸다.
/// </summary>
public sealed partial class DbToDbViewModel : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly IDbToDbWindows _windows;
    private readonly SynchronizationContext? _ui;

    /// <summary>미리보기 전/후 전시·규칙 표시에 쓰는 뷰 전용 복호화 컨텍스트.</summary>
    private readonly CryptoContext _viewCrypto = new();

    private string _sourceConnText = "";
    private string _targetConnText = "";
    private string _maxRowsText = "0";
    private bool _useDecryption = true;
    private int _loadPolicyIndex;
    private string _rebuildConfirm = "";
    private bool _emptyOnMissing = true;
    private string _cryptoRuleInfo = "아직 확인 전 — 소스 종류 선택 후 [🔐 Oracle 암호화 추출] 또는 테이블 선택 시 자동 확인됩니다.";
    private string _classScopeInfo = "선택하지 않으면 전체 이관(기존 동작). CLASS를 고르면 해당 함정급 서브트리 + 참조 공유데이터만 이관합니다.";

    /// <param name="dialogs">메시지 · 파일/폴더 고르기 창구.</param>
    /// <param name="windows">하위 창 창구(뷰가 구현).</param>
    public DbToDbViewModel(IDialogService dialogs, IDbToDbWindows windows)
    {
        _dialogs = dialogs;
        _windows = windows;
        _ui = SynchronizationContext.Current;

        InitRunCommands();
        Tables = new DbToDbTablesViewModel(dialogs, windows, () => UseDecryption, _viewCrypto, RefreshViewCryptoAsync);
        Restore = new DumpRestoreViewModel(dialogs, _gate);

        TestSourceCommand = new AsyncRelayCommand(() => TestConnAsync(SourceKind, SourceMode, SrcConn,
            $"소스 ({DbProvider.DisplayName(SourceKind)} · {DbProvider.ModeName(SourceMode)})"));
        TestTargetCommand = new AsyncRelayCommand(() => TestConnAsync(
            DbProviderKind.MsSql, DbConnectionMode.Direct, DstConn, "타겟 (NAIMS2 / MsSQL)"));
        OpenPastResultCommand = new RelayCommand(OpenPastResult);
        LoadClassesCommand = new AsyncRelayCommand(LoadClassListAsync);
        SelectAllClassesCommand = new RelayCommand(() => SetAllClasses(true), () => ClassItems.Count > 0);
        ClearClassesCommand = new RelayCommand(() => SetAllClasses(false), () => ClassItems.Count > 0);

        // 시작 화면에서 접속·경로를 바꾸면 이 화면의 표시도 따라 바뀌게 한다.
        Session.PropertyChanged += (_, _) => OnUi(SyncFromSession);
    }

    private static AppSession Session => AppSession.Current;
    private static DbProviderKind SourceKind => Session.SourceKind;
    private static DbConnectionMode SourceMode => Session.SourceMode;
    private static string SrcConn => Session.SourceConn.Trim();
    private static string DstConn => Session.TargetConn.Trim();

    /// <summary>테이블 열람(좌측 목록 · 작업 패널).</summary>
    public DbToDbTablesViewModel Tables { get; }

    /// <summary>덤프 복구 패널.</summary>
    public DumpRestoreViewModel Restore { get; }

    public ICommand TestSourceCommand { get; }
    public ICommand TestTargetCommand { get; }
    public ICommand OpenPastResultCommand { get; }
    public ICommand LoadClassesCommand { get; }
    public ICommand SelectAllClassesCommand { get; }
    public ICommand ClearClassesCommand { get; }

    /// <summary>소스 접속 표시(종류 · 방식 · 비밀번호 지운 문자열).</summary>
    public string SourceConnText { get => _sourceConnText; private set => SetProperty(ref _sourceConnText, value); }

    /// <summary>타겟 접속 표시(비밀번호 지운 문자열).</summary>
    public string TargetConnText { get => _targetConnText; private set => SetProperty(ref _targetConnText, value); }

    /// <summary>테이블당 최대 행수 칸(0 = 전체).</summary>
    public string MaxRowsText { get => _maxRowsText; set => SetProperty(ref _maxRowsText, value); }

    /// <summary>파일이 없어도 행은 적재(blob 은 빈 값). 끄면 그 행을 통째로 스킵한다.</summary>
    public bool EmptyOnMissing { get => _emptyOnMissing; set => SetProperty(ref _emptyOnMissing, value); }

    /// <summary>
    /// [찾기:복호토글] '복호화 불러오기'. 끄면 [Oracle 암호화 추출]을 막고 규칙 표시를 '원문 그대로'로 바꾼다.
    /// 이미 평문으로 dump 된 소스를 그대로 이관할 때 쓴다.
    /// </summary>
    public bool UseDecryption
    {
        get => _useDecryption;
        set
        {
            if (!SetProperty(ref _useDecryption, value)) return;
            CryptoRuleInfo = value
                ? "복호화 사용 — 소스 종류 선택 후 [🔐 Oracle 암호화 추출] 또는 테이블 선택 시 규칙이 확인됩니다."
                : "🔓 복호화 끔 — 이름 컬럼을 복호화하지 않고 원문 그대로 이관합니다(이미 평문으로 dump 된 소스용).";
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>복호화 규칙 문구.</summary>
    public string CryptoRuleInfo { get => _cryptoRuleInfo; private set => SetProperty(ref _cryptoRuleInfo, value); }

    // [NAIMS-ISSUE:REBUILD-VS-KEY]
    /// <summary>
    /// 적재 방식: 0 = 멱등 보충, 1 = 전량 재구축. 바뀌면 그 뜻을 상태줄에 분명히 남긴다 —
    /// '전량 재구축' 은 타겟을 지우는 방식이라, 고른 순간 무슨 일이 벌어지는지 알아야 한다.
    /// (실제 삭제 승인은 커밋 직전 게이트에서 서버·DB 를 확인하며 다시 받는다.)
    /// </summary>
    public int LoadPolicyIndex
    {
        get => _loadPolicyIndex;
        set
        {
            if (!SetProperty(ref _loadPolicyIndex, value)) return;
            OnPropertyChanged(nameof(IsRebuild));
            // [NAIMS-ISSUE:REBUILD-GUARD] 지울 DB 이름을 직접 타이핑해야 재구축이 열린다.
            //   체크박스는 습관적으로 눌리지만, 이름은 대상을 한 번 읽어야 칠 수 있다.
            //   비워 두면 실행기가 "확인 불일치" 로 거부한다 — UI 를 우회해도 마찬가지다.
            if (!IsRebuild) RebuildConfirm = "";

            var db = DbToDbOptions.DatabaseOf(DstConn);
            RunStatus = IsRebuild
                ? $"⚠ 전량 재구축 — [{db}] 의 이관 대상 STD_* 를 비우고 처음부터 넣습니다. "
                  + $"진행하려면 오른쪽 칸에 '{db}' 를 입력하세요. (리허설에서는 실제로 지우지 않습니다)"
                : "멱등 보충 — 기존 행은 재사용하고 없는 것만 추가합니다.";
        }
    }

    /// <summary>전량 재구축을 골랐는지(확인 칸이 열린다).</summary>
    public bool IsRebuild => LoadPolicyIndex == 1;

    /// <summary>전량 재구축 확인 — 지울 데이터베이스 이름을 그대로 입력.</summary>
    public string RebuildConfirm { get => _rebuildConfirm; set => SetProperty(ref _rebuildConfirm, value); }

    // ── 이관 범위: CLASS(함정급) 단위 선택 ──

    public ObservableCollection<ClassScopeItem> ClassItems { get; } = new();

    public bool HasClassItems => ClassItems.Count > 0;

    public string ClassScopeInfo { get => _classScopeInfo; private set => SetProperty(ref _classScopeInfo, value); }

    /// <summary>UI 스레드에서 실행한다(이미 UI 스레드면 다음 차례에).</summary>
    private void OnUi(Action a)
    {
        if (_ui != null) _ui.Post(_ => a(), null);
        else a();
    }

    /// <summary>AppSession 값을 이 화면의 표시용 칸에 반영한다(읽기 전용 전시 + CLASSIFICATION 경로).</summary>
    private void SyncFromSession()
    {
        SourceConnText = $"[{DbProvider.DisplayName(Session.SourceKind)} · {DbProvider.ModeName(Session.SourceMode)}]  "
                       + AppSession.StripPassword(Session.SourceConn);
        TargetConnText = AppSession.StripPassword(Session.TargetConn);
        if (Tables.ClassificationRoot != Session.ClassificationRoot)
            Tables.ClassificationRoot = Session.ClassificationRoot;
    }

    /// <summary>화면이 뜰 때.</summary>
    public void OnLoaded()
    {
        SyncFromSession();
        Tables.ProbeRoot();
    }

    /// <summary>지정한 DB에 실제로 접속해 버전 SQL을 실행하고 성공/실패를 알린다. 예외는 실패 메시지로만 전시한다.</summary>
    private async Task TestConnAsync(DbProviderKind kind, DbConnectionMode mode, string connStr, string label)
    {
        try
        {
            await using var conn = DbProvider.CreateConnection(kind, mode, connStr);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = DbProvider.VersionSql(kind);
            var v = (await cmd.ExecuteScalarAsync())?.ToString() ?? "";
            var head = v.Split('\n').FirstOrDefault()?.Trim() ?? "";
            _dialogs.ShowInfo($"✅ {label} 연결 성공\n\n{head}", "DB 연결 시험");
        }
        catch (Exception ex)
        {
            _dialogs.ShowError($"❌ {label} 연결 실패\n\n{ex.Message}", "DB 연결 시험");
        }
    }

    /// <summary>
    /// 화면 입력(최대 행수 · CLASSIFICATION 루트 · 체크된 CLASS · 적재 방식 · 저장된 사람 결정)을 모아 실행 옵션을 만든다.
    /// CLASS를 하나도 안 고르면 빈 필터가 되어 전체 이관(기존 동작)으로 동작한다.
    /// 최대 행수 입력이 비어있지 않은데 숫자가 아니면 경고 후 null.
    /// </summary>
    private DbToDbOptions? BuildOptions(RunMode mode)
    {
        var maxRowsText = MaxRowsText.Trim();
        int maxRows = 0;
        if (maxRowsText.Length > 0 && !int.TryParse(maxRowsText, out maxRows))
        {
            _dialogs.ShowWarning(
                $"테이블당 최대 행수 '{maxRowsText}' 를 숫자로 해석할 수 없습니다.\n" +
                "비우거나 0(무제한) 또는 정수를 입력하세요.",
                "실행 옵션");
            return null;
        }

        // 체크된 CLASS_ID 만 필터로 전달. 아무것도 안 고르면 빈 컬렉션 → 전체 이관(기존 동작).
        var classFilter = ClassItems.Where(c => c.IsChecked).Select(c => c.ClassId).ToArray();

        return new DbToDbOptions
        {
            SourceKind = SourceKind,
            SourceMode = SourceMode,
            SourceConnStr = SrcConn,
            TargetConnStr = DstConn,
            Mode = mode,
            MaxRowsPerTable = maxRows,
            UseDecryption = UseDecryption,   // [찾기:복호토글]
            ClassificationRoot = Tables.ClassificationRoot.Trim(),   // [NAIMS-ISSUE:SNIPPET-ROOTS] 단일 루트
            ClassFilter = classFilter,
            RebuildTargets = IsRebuild,
            RebuildConfirmDatabase = RebuildConfirm.Trim(),
            EmptyOnMissingFile = EmptyOnMissing,
            // [찾기:고아해결] [NAIMS-ISSUE:MANUAL-FK] 저장된 것이 없으면 빈 표 — 종전과 똑같이 동작한다.
            ManualFkMap = ManualFkStore.Load(),
            // [찾기:파일부재해결] 저장된 것이 없으면 빈 표 — 종전과 똑같이 동작한다.
            MissingFileActions = ManualFileDecisionStore.Load(),
            // [찾기:충돌해결] 저장된 것이 없으면 빈 표 — 전부 '유지'(종전 동작).
            ConflictDecisions = ManualConflictStore.Load(),
        };
    }

    // [찾기:사후조회]
    /// <summary>
    /// 지난 세션 폴더를 골라 결과 창을 다시 연다.
    ///
    /// 이관 결과를 "돌린 직후" 에만 볼 수 있으면, 확인이 필요할 때는 이미 창이 닫혀 있다.
    /// 필요한 기록은 세션 폴더에 이미 다 있으므로(06_mapping_records.json) 그것으로 되살린다.
    /// DB 를 다시 읽는 것이 아니라 그때 무슨 일이 있었는지를 읽는 것이라, 그 뒤 DB 가 바뀌어도
    /// 당시 짝이 그대로 나온다 — 대조는 지금 DB 를 조회해 하므로 차이가 있으면 그대로 보인다.
    /// </summary>
    private void OpenPastResult()
    {
        var usable = SessionResultLoader.List(SessionResultLoader.DefaultLogsRoot).Where(s => s.HasRecords).ToList();
        if (usable.Count == 0)
        {
            _dialogs.ShowInfo(
                "되살릴 수 있는 세션이 없습니다.\n\n" +
                "커밋까지 끝난 세션만 레코드 짝(06_mapping_records.json)을 남깁니다. " +
                "리허설만 한 세션은 대조할 짝이 없어 결과 창을 열 수 없습니다.",
                "지난 이관 결과");
            return;
        }

        var file = _dialogs.PickOpenFile(
            "세션 폴더의 06_mapping_records.json 을 고르세요",
            "레코드 매핑 (06_mapping_records.json)|06_mapping_records.json|모든 파일 (*.*)|*.*",
            usable[0].Dir, "06_mapping_records.json");
        if (file == null) return;

        var dir = Path.GetDirectoryName(file) ?? "";
        var rep = SessionResultLoader.Load(dir, out var err);
        if (rep == null)
        {
            _dialogs.ShowWarning(err, "지난 이관 결과");
            return;
        }

        try
        {
            // 대조는 '지금' 접속된 소스·타겟으로 한다 — 기록은 그때 것이지만, 확인하려는 것은 현재 DB 다.
            if (BuildOptions(RunMode.DryRun) is not { } opt)
            {
                _dialogs.ShowInfo("현재 접속 설정을 읽지 못했습니다 — 소스·타겟 연결을 먼저 확인하세요.", "");
                return;
            }
            _windows.ShowResult(rep, opt);
            RunStatus = $"지난 결과를 열었습니다 — {Path.GetFileName(dir)} " +
                        $"(표 {rep.Tables.Count}개 · 짝 {rep.Tables.Sum(t => t.IdPairs.Count):N0}건). " +
                        "대조는 지금 접속된 소스·타겟으로 수행됩니다.";
        }
        catch (Exception ex)
        {
            _dialogs.ShowInfo("결과 창을 열지 못했습니다: " + ex.Message, "");
        }
    }

    // ══════════ 복호화 규칙 표시 ══════════

    /// <summary>현재 소스 종류·커넥션으로 뷰 복호화 컨텍스트를 확인(Probe)한다.</summary>
    private async Task EnsureViewCryptoAsync()
    {
        _viewCrypto.DecryptionEnabled = UseDecryption;   // [찾기:복호토글]
        try { await _viewCrypto.ProbeAsync(SourceKind, SourceMode, SrcConn); }
        catch { /* 규칙 표시는 부가 기능이라 실패해도 조회를 막지 않는다 */ }
    }

    /// <summary>복호화 컨텍스트를 확인하고 규칙 문구를 갱신한다(테이블 열람이 레코드를 읽기 전에 부른다).</summary>
    private async Task RefreshViewCryptoAsync()
    {
        await EnsureViewCryptoAsync();
        UpdateCryptoRuleInfo();
    }

    /// <summary>복호화 규칙 문구를 갱신한다.</summary>
    private void UpdateCryptoRuleInfo()
    {
        CryptoRuleInfo = $"[{DbProvider.DisplayName(_viewCrypto.SourceKind)}] " + _viewCrypto.RuleDescription();
    }

    // ══════════ 이관 범위: CLASS(함정급) 단위 선택 ══════════

    /// <summary>선택된 소스 종류·커넥션으로 CLASS 목록을 읽어 체크 목록으로 보여 준다(버튼·자동 시작 공용).</summary>
    private async Task LoadClassListAsync()
    {
        ClassScopeInfo = "CLASS 목록 조회 중…";
        try
        {
            var resolver = new ClassScopeResolver(SourceKind, SourceMode, SrcConn);
            var list = await resolver.LoadClassListAsync();

            // 기존 체크 상태를 유지한 채 목록을 갱신한다.
            var prevChecked = ClassItems.Where(c => c.IsChecked).Select(c => c.ClassId).ToHashSet();
            ClassItems.Clear();
            foreach (var (id, label) in list)
            {
                var item = new ClassScopeItem { ClassId = id, Label = label, IsChecked = prevChecked.Contains(id) };
                item.PropertyChanged += (_, _) => UpdateClassScopeInfo();
                ClassItems.Add(item);
            }

            OnPropertyChanged(nameof(HasClassItems));
            CommandManager.InvalidateRequerySuggested();
            UpdateClassScopeInfo();
        }
        catch (Exception ex)
        {
            ClassScopeInfo = "CLASS 목록 조회 실패: " + ex.Message;
        }
    }

    private void SetAllClasses(bool value)
    {
        foreach (var c in ClassItems) c.IsChecked = value;
        UpdateClassScopeInfo();
    }

    /// <summary>선택 개수에 따라 안내 문구를 갱신한다.</summary>
    private void UpdateClassScopeInfo()
    {
        int n = ClassItems.Count(c => c.IsChecked);
        ClassScopeInfo = n == 0
            ? $"전체 {ClassItems.Count}개 CLASS — 미선택이므로 전체 이관(기존 동작)."
            : $"{n}개 CLASS 선택 — 해당 함정급 서브트리 + 참조 공유데이터만 이관합니다.";
    }
}
