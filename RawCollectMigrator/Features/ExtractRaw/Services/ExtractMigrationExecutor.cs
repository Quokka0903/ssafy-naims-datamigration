using System.Data;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.ExtractRaw.Services.ExtractRowInserter;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>
/// 발췌 원음(협대역/단주기) → NAIMS2 PREC_SRC_* 계열 이관.
///
/// ── 구조 (2026-07-21 타겟 DB 실측으로 확정) ──
///   PREC_SRC_SIG                     REF_EXT_SIG_ID = -1 (FK 아님), IS_LEGACY = 1
///     ├─ PREC_SRC_COLLECT_SUPPLEMENT 보조정보.alg 바이너리
///     ├─ [협대역] PREC_SRC_NB_SIG    → EXTRACT_DATA_STORE (DATA_TYPE='wav_nb')
///     └─ [단주기] PREC_SRC_SS_SIG_EVENT → EXTRACT_DATA_STORE (DATA_TYPE='wav_ss_event')
///            └─ PREC_SRC_SS_SIG_SEGMENT
///
///   ※ EXT_SIG 경로를 쓰지 않는 이유: 클라이언트가 EXT_SIG → PREC_SRC_SIG 로 복제한 뒤
///     EXT_SIG 를 삭제하므로, 이관은 최종 상태인 PREC_SRC_SIG 에 직접 넣는다.
///     덕분에 EXT_SIG.REF_RAW_COLLECT_SIG_ID(NOT NULL FK) 의존이 사라져
///     수집 원음 없이도 독립 이관이 가능하다.
///
/// ── 시간 규약 (260626_데이터 시간 값 예시.pptx) ──
///   *_DATETIME              : KST wall-clock 그대로 (UTC 변환 금지)
///   SS EVENT/SEGMENT의
///   START/END_MICROSEC      : KST 자정 기준 offset microseconds
///                             예) 12:34:56.789 → 45,296,789,000
///   (SPECTROGRAM 계열은 epoch μs 라 기준이 다르므로 혼동 주의)
///
/// ── 주파수 규약 (기존 PREC_SRC_NB_SIG 실측) ──
///   LOFAR/DEMON_START_FREQ = 0, *_END_FREQ = 샘플레이트/2 (나이퀴스트)
///   예) sr 32768 → 16384,  sr 6144 → 3072
/// </summary>
public static class ExtractMigrationExecutor
{
    public const string DataTypeNb = "wav_nb";
    public const string DataTypeSs = "wav_ss_event";

    /// <summary>폴더명에 박힌 14자리 타임스탬프(yyyyMMddHHmmss).</summary>
    private static readonly Regex StampRx = new(@"_(\d{14})(?:_|\.|$)", RegexOptions.Compiled);

    // ── 시간 유틸 ────────────────────────────────────────────────

    /// <summary>KST 자정 기준 offset microseconds. SS EVENT/SEGMENT 전용 규약.</summary>
    public static long ToDayOffsetMicros(DateTime kst)
        => (long)Math.Round(kst.TimeOfDay.TotalMilliseconds * 1000.0);

    /// <summary>
    /// 레거시 .lst 시간값을 자정 offset μs 로 정규화한다.
    /// 레거시 값은 이미 μs 단위(FrameCount = Length/15625 → 15.625ms = 64fps)이므로
    /// 하루 범위 안이면 그대로 쓰고, 벗어나면 하루로 접는다.
    /// </summary>
    public static long NormalizeDayOffsetMicros(long raw)
    {
        const long Day = 86_400_000_000L;
        if (raw < 0) return 0;
        return raw < Day ? raw : raw % Day;
    }

    /// <summary>폴더명에서 녹음 시작 시각을 뽑는다. 없으면 폴더 수정시각으로 대체.</summary>
    public static DateTime ResolveRecordingTime(ExtractItem item)
    {
        var m = StampRx.Match(item.ItemName);
        if (m.Success && DateTime.TryParseExact(
                m.Groups[1].Value, "yyyyMMddHHmmss", null,
                System.Globalization.DateTimeStyles.None, out var dt))
            return dt;

        return item.LastWriteTime == DateTime.MinValue ? DateTime.Now : item.LastWriteTime;
    }

    /// <summary>PREC_SRC_SIG 의 RECORDING_* 3필드와 그 출처 표기.</summary>
    /// <param name="System">RECORDING_SYSTEM(정본 표기, 식별 실패 시 "ETC").</param>
    /// <param name="DateTime">RECORDING_DATETIME.</param>
    /// <param name="Vessel">RECORDING_VESSEL(없으면 빈 문자열).</param>
    /// <param name="Source">각 값을 어느 파일에서 가져왔는지의 사람이 읽는 요약(로그용).</param>
    public readonly record struct RecordingMeta(string System, DateTime DateTime, string Vessel, string Source);

    /// <summary>
    /// [NAIMS-ISSUE:DMF-METADATA] 자료관리파일.DMF 는 "있으면 채우고 없으면 넘어가는" 메타데이터다
    ///   (사용자 확정 2026-08-19). 다만 있는데 흘리면 안 되므로 출처를 여기서 명시적으로 고르고
    ///   무엇을 썼는지 문자열로 남긴다.
    ///   · RECORDING_SYSTEM — DMF [LIST]수집체계 가 유일하게 신뢰할 수 있는 출처다.
    ///     .alg szDetVesselClass 는 AAS 자료에서만 체계명이고, CDMU 자료에서는 함정급("214")이나
    ///     시험 오염값("aaa"/"test"/"OT_옥포")이라 전부 ETC 로 떨어진다(실측 대조 2026-08-19).
    ///     그래서 DMF 로 식별되면 DMF 를 쓰고, 아니면 .alg 로 내려간다.
    ///   · RECORDING_DATETIME — DMF [LIST]수집일시 는 시분초까지 있고, .alg 는 날짜(YYYYMMDD)뿐이며,
    ///     폴더명 스탬프는 애초에 수집이 아니라 *수신* 일시다
    ///     (실측: 폴더 ISUS90_20191126151223 ↔ DMF 수집일시 20191017001900). 정밀한 것부터 쓴다.
    ///   · RECORDING_VESSEL — 원천은 .alg szDetVesselName 이고 DMF [LIST]수집함 은 그 전사본이므로
    ///     .alg 를 먼저 보고 비었을 때만 DMF 로 보완한다.
    /// </summary>
    /// <param name="it">대상 항목(스캔 시 파싱해 둔 DMF 를 들고 있다).</param>
    /// <param name="alg">파싱된 보조정보.alg(없으면 null).</param>
    /// <param name="fallback">두 출처 모두 시각을 주지 못할 때 쓸 값(폴더명 스탬프 = 수신일시).</param>
    /// <returns>결정된 세 값과 출처 표기.</returns>
    public static RecordingMeta ResolveRecordingMeta(ExtractItem it, AlgInfo? alg, DateTime fallback)
    {
        var dmf = it.Dmf;
        var from = new List<string>();

        string system;
        if (dmf != null && RecordingSystem.IsIdentified(dmf.RecordingSystem))
        { system = RecordingSystem.Normalize(dmf.RecordingSystem); from.Add($"체계=DMF({dmf.RecordingSystem})"); }
        else if (alg != null && RecordingSystem.IsIdentified(alg.DetVesselClass))
        { system = alg.RecordingSystemMapped; from.Add($"체계=alg({alg.DetVesselClass})"); }
        else
        { system = "ETC"; from.Add("체계=ETC(식별불가)"); }

        DateTime when;
        if (dmf?.CollectDateTime is { } dmfDt)      { when = dmfDt;   from.Add("수집일시=DMF"); }
        else if (alg?.RecordingDateTime is { } aDt) { when = aDt;     from.Add("수집일시=alg(날짜만)"); }
        else                                        { when = fallback; from.Add("수집일시=폴더명(수신일시)"); }

        string vessel = (alg?.DetVesselName ?? "").Trim();
        if (vessel.Length > 0) from.Add("함정=alg");
        else if (!string.IsNullOrEmpty(dmf?.RecordingVessel)) { vessel = dmf!.RecordingVessel; from.Add("함정=DMF"); }

        return new RecordingMeta(system, when, vessel, string.Join(" · ", from));
    }

    // ── 실행 ─────────────────────────────────────────────────────

    /// <summary>
    /// 발췌 원음 항목들을 순회하며 실제 이관을 수행한다(DB 다중 INSERT · 항목별 트랜잭션).
    ///
    /// 트랜잭션 경계: 항목 1건 = 트랜잭션 1개. 그 안에서 PREC_SRC_SIG → (보조정보) →
    /// EXTRACT_DATA_STORE → 협대역 NB_SIG / 단주기 SS_EVENT·SS_SEGMENT 를 부모→자식 순으로 넣는다.
    /// 정상이면 Commit, DryRun 이면 Rollback(시험완료), 예외면 Rollback(실패)하고 다음 항목으로 넘어간다.
    /// 취소(OperationCanceledException) 시 현재 항목을 롤백한 뒤 예외를 다시 던진다.
    /// SkipDuplicates 옵션이 켜져 있고 PREC_SRC_SIG_NAME 이 이미 있으면 해당 항목은 건너뛴다.
    /// 진행 상황·각 항목의 MigStatus/MigError/집계값은 부작용으로 갱신된다.
    /// </summary>
    /// <param name="connStr">타겟 MsSQL 연결 문자열.</param>
    /// <param name="items">이관할 발췌 원음 항목들.</param>
    /// <param name="progress">단계·진행 건수 보고용(없으면 무시).</param>
    /// <param name="ct">비동기 취소 토큰(취소 시 현재 항목 롤백 후 예외 전파).</param>
    /// <param name="options">DryRun·중복 스킵·최대 WAV 크기 옵션(null 이면 기본값).</param>
    public static async Task RunAsync(
        string connStr,
        IEnumerable<ExtractItem> items,
        IProgress<ExtractProgress>? progress,
        CancellationToken ct,
        ExtractOptions? options = null)
    {
        var opt = options ?? new ExtractOptions();

        await using var conn = new SqlConnection(connStr);
        await conn.OpenAsync(ct);

        // [찾기:세대] 발췌 트랙도 개명된 열(OPERATION_STATE)과 1-based ENUM 을 쓴다.
        //   섞인 DB 면 여기서 멈춘다 — 적재해 보고 깨지는 것보다 먼저 막는 편이 싸다.
        var profile = await TargetProfile.ProbeAsync(connStr, null, ct);

        var list = items.ToList();
        var prog = new ExtractProgress { Total = list.Count };

        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var it = list[i];

            prog.Done = i;
            prog.CurrentItem = it.ItemName;
            prog.Phase = "시작";
            progress?.Report(prog);

            await MigrateItemAsync(conn, it, profile, opt, prog, progress, ct);
        }

        prog.Done = list.Count;
        prog.Phase = "완료";
        prog.CurrentItem = "";
        progress?.Report(prog);
    }

    /// <summary>항목 한 건을 자기 트랜잭션 안에서 이관하고 상태 · 오류 · 집계를 항목에 남긴다.</summary>
    private static async Task MigrateItemAsync(
        SqlConnection conn, ExtractItem it, TargetProfile profile, ExtractOptions opt,
        ExtractProgress prog, IProgress<ExtractProgress>? progress, CancellationToken ct)
    {
        it.MigStatus = "진행중";
        it.MigError = "";
        it.MigEventSource = "";   // 재실행 시 지난 회차의 원천 표기가 남지 않게 초기화
        it.MigMetaSource = "";

        if (opt.SkipDuplicates && await ExistsAsync(conn, it.ItemName, ct))
        {
            it.MigStatus = "건너뜀";
            it.MigError = "이미 이관된 항목 (PREC_SRC_SIG_NAME 중복)";
            return;
        }

        using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        var run = new ExtractItemRun(conn, tx, it, profile, opt, prog, progress, ct);
        try
        {
            int suppN = await InsertItemAsync(run);
            it.MigDataStoreCount = run.DataCount;
            it.MigDetailCount = run.DetailCount;
            await FinishItemAsync(run, suppN);
        }
        catch (OperationCanceledException)
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { }
            it.MigStatus = "취소";
            throw;
        }
        catch (Exception ex)
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { }
            it.MigStatus = "실패";
            it.MigError = ExceptionText.Describe(ex);
        }
    }

    /// <summary>PREC_SRC_SIG → 보조정보 → 종류별 자식(협대역 / 단주기) 순으로 넣는다.</summary>
    /// <returns>넣은 보조정보 행 수.</returns>
    private static async Task<int> InsertItemAsync(ExtractItemRun run)
    {
        var it = run.Item;

        // 0) 보조정보 파싱 → RECORDING_* 채우기
        run.Phase("보조정보.alg 파싱");
        AlgInfo? alg = it.HasAlg && it.AlgPath != null ? AlgParser.TryParse(it.AlgPath) : null;

        // 대표 WAV 헤더에서 샘플레이트/길이 확보
        var firstWav = it.WavPaths.FirstOrDefault();
        var wh = firstWav != null ? WavHeader.TryRead(firstWav) : default;
        int sampleRate = wh.SampleRate > 0 ? wh.SampleRate : 0;

        run.RecordingTime = ResolveRecordingTime(it);

        // 1) PREC_SRC_SIG
        run.Phase("PREC_SRC_SIG");
        run.SigId = await InsertSigAsync(run.Conn, run.Tx, it, alg, sampleRate, run.RecordingTime, run.Profile, run.Ct);
        it.MigSigId = run.SigId;

        // 2) 보조정보
        int suppN = 0;
        if (it.HasAlg && it.AlgPath != null)
        {
            run.Phase("PREC_SRC_COLLECT_SUPPLEMENT");
            suppN = await InsertSupplementAsync(run.Conn, run.Tx, run.SigId, it.AlgPath, alg, run.Profile, run.Ct);
        }
        it.MigSupplementCount = suppN;

        if (it.Kind == ExtractKind.NarrowBand)
            await InsertNarrowBandAsync(run);
        else
            await InsertShortPeriodAsync(run);
        return suppN;
    }

    /// <summary>DryRun 이면 롤백(시험완료), 아니면 커밋(완료)하고 항목 상태를 남긴다.</summary>
    private static async Task FinishItemAsync(ExtractItemRun run, int suppN)
    {
        var it = run.Item;
        if (run.Options.DryRun)
        {
            await run.Tx.RollbackAsync(run.Ct);
            it.MigStatus = "시험완료";
            it.MigError = $"DRY RUN — 롤백됨 (SIG 1, SUPP {suppN}, STORE {run.DataCount}, 상세 {run.DetailCount}"
                        + (run.Skipped > 0 ? $", 크기초과 {run.Skipped} 제외" : "") + ")";
        }
        else
        {
            await run.Tx.CommitAsync(run.Ct);
            it.MigStatus = "완료";
            if (run.Skipped > 0) it.MigError = $"WAV {run.Skipped}건은 크기 초과로 제외";
        }
    }

    /// <summary>3-A) 협대역: WAV 1개 → EXTRACT_DATA_STORE + PREC_SRC_NB_SIG.</summary>
    private static async Task InsertNarrowBandAsync(ExtractItemRun run)
    {
        foreach (var wav in run.Item.WavPaths)
        {
            run.Ct.ThrowIfCancellationRequested();
            if (TooBig(wav, run.Options)) { run.Skipped++; continue; }

            run.Phase("EXTRACT_DATA_STORE (협대역)");
            int storeId = await InsertDataStoreAsync(run.Conn, run.Tx, wav, DataTypeNb, run.Ct);
            run.DataCount++;

            var h = WavHeader.TryRead(wav);
            var start = run.RecordingTime;
            var end = h.AudioLengthSec > 0 ? run.RecordingTime.AddSeconds(h.AudioLengthSec) : run.RecordingTime;

            run.Phase("PREC_SRC_NB_SIG");
            await InsertNbSigAsync(run.Conn, run.Tx, run.SigId, storeId, start, end, h.SampleRate, run.Profile, run.Ct);
            run.DetailCount++;
        }
    }

    /// <summary>
    /// 3-B) 단주기: 이벤트가 주체다. 정렬된 WAV 를 이벤트에 min 개수만큼 붙인다.
    ///   · 참조 SdLoader: events[i] ↔ 파일명 정렬된 Signal_i.wav, n = min(wav, event)
    ///   · REF_EXTRACT_DATA_STORE_ID 는 NOT NULL 이라 이벤트마다 WAV 가 반드시 필요 → min 이 상한
    ///   · 이벤트/세그먼트 START_MICROSEC 은 (부모, START) 유니크 → 실제 .lst 시각(정밀)을 쓰고
    ///     같은 시작시각이 겹치면 건너뛴다(레거시 중복 방어).
    /// </summary>
    private static async Task InsertShortPeriodAsync(ExtractItemRun run)
    {
        var it = run.Item;
        run.Phase("이벤트 목록 파싱");
        var events = LoadShortPeriodEvents(it);

        var wavs = it.WavPaths
            .Where(w => !TooBig(w, run.Options))
            .OrderBy(w => w, StringComparer.OrdinalIgnoreCase)
            .ToList();
        run.Skipped += it.WavPaths.Length - wavs.Count;

        if (events.Count == 0)
            await InsertFallbackEventsAsync(run, wavs);
        else
            await InsertMatchedEventsAsync(run, wavs, events);
    }

    /// <summary>
    /// 단주기 이벤트 목록을 원천 우선순위대로 읽고, 실제로 쓴 원천을 항목에 남긴다.
    /// [NAIMS-ISSUE:SPSLIST-PRIORITY] 이벤트 원천 우선순위 = SPSlist.txt 우선(사용자 확정).
    ///   ※ 레거시는 정반대다 — AAS(ModelPreciseAnalysis.cpp:4492)도 CDMU
    ///     (ShortSignalProcessMainDlg.cpp:1486)도 이벤트리스트.lst 가 있으면 그걸 읽고
    ///     없을 때만 SPSlist.txt 로 내려간다. 우리는 뒤집는다: SPSlist 가 신호처리기가
    ///     직접 쓴 원본(이벤트·세그먼트 수치가 온전)이고, .lst 는 정밀분석 단계에서
    ///     사람이 손댄 뒤 다시 쓴 파생물이라 없는 폴더도 많기 때문이다.
    ///   순서: ① SPSlist 로 읽는다 → ② 실패하거나 0건이면 이벤트리스트.lst 로 내려간다
    ///         → ③ 둘 다 실패해야 항목 실패. ①이 성공하면 .lst 는 아예 보지 않는다.
    ///   · SPSlist 레이아웃(AAS packed / CDMU 구조체 통째)은 SpsListReader 가 자동 판별한다.
    ///   · 오류는 "실제로 사용한 원천" 것만 남긴다 — 예전엔 .lst 오류가 남아 있으면
    ///     SPSlist 로 정상 파싱해도 항목이 실패로 처리되는 버그가 있었다.
    /// </summary>
    private static List<SdEvent> LoadShortPeriodEvents(ExtractItem it)
    {
        var (events, source, spsError) = ReadSpsListEvents(it);
        string? parseError = null;

        // SPSlist 가 못 읽혔거나 0건일 때만 .lst 로 내려간다(우선권 유지).
        if (events.Count == 0 && it.HasEventList && it.EventListPath != null)
        {
            var lst = EventListReader.Read(it.EventListPath);
            if (lst.events.Count > 0 || lst.error != null)
            {
                events = lst.events;
                parseError = lst.error;   // 실제 사용한 원천의 오류로 교체
                source = $"이벤트리스트.lst 이벤트 {lst.events.Count}";
                // SPSlist 가 있는데도 .lst 로 내려왔으면 왜 그랬는지 반드시 남긴다.
                if (spsError != null)
                    source += $" (SPSlist 파싱 실패로 대체 — {spsError})";
                else if (it.HasSpsList)
                    source += " (SPSlist 이벤트 0건이라 대체)";
            }
        }

        // SPSlist 만 있고 그마저 실패했다면 그 오류가 이 항목의 실패 사유다.
        if (events.Count == 0 && parseError == null && spsError != null)
            parseError = spsError;

        // [NAIMS-ISSUE:PARSE-SILENT-PARTIAL] 손상 파일의 부분 파싱을 "완료" 로 위장하지 않는다.
        //   파싱이 도중에 끊겼으면 이 항목은 이관하지 않고 오류로 남긴다 — 일부 이벤트만
        //   들어간 채 완료로 표기되면 나중에 누락을 발견할 방법이 없다.
        if (parseError != null)
            throw new InvalidOperationException(
                $"이벤트 목록 파싱 실패 — {parseError}. 원본 파일을 확인한 뒤 다시 이관하세요.");

        if (source.Length == 0)
            source = it.HasSpsList || it.HasEventList
                ? "이벤트 원천 0건 — WAV 단위 최소 이벤트로 생성"
                : "인덱스 파일 없음 — WAV 단위 최소 이벤트로 생성";
        it.MigEventSource = source;
        return events;
    }

    /// <summary>① SPSlist.txt 로 읽는다. 성공(1건 이상)이면 이벤트와 원천 표기, 아니면 빈 목록과 그 오류.</summary>
    private static (List<SdEvent> Events, string Source, string? Error) ReadSpsListEvents(ExtractItem it)
    {
        if (!it.HasSpsList || it.SpsListPath == null) return (new List<SdEvent>(), "", null);

        var sps = SpsListReader.Read(it.SpsListPath);
        if (sps.error == null && sps.events.Count > 0)
            return (sps.events,
                    $"SPSlist.txt[{SpsListReader.DescribeLayout(sps.layout)}] 이벤트 {sps.events.Count}",
                    sps.error);
        return (new List<SdEvent>(), "", sps.error);
    }

    /// <summary>이벤트 정보가 없으면 WAV 마다 최소 이벤트를 만들되 순번으로 시작시각을 어긋낸다.</summary>
    private static async Task InsertFallbackEventsAsync(ExtractItemRun run, List<string> wavs)
    {
        for (int k = 0; k < wavs.Count; k++)
        {
            run.Ct.ThrowIfCancellationRequested();
            run.Phase($"EXTRACT_DATA_STORE ({k + 1}/{wavs.Count})");
            int storeId = await InsertDataStoreAsync(run.Conn, run.Tx, wavs[k], DataTypeSs, run.Ct); run.DataCount++;
            var h = WavHeader.TryRead(wavs[k]);
            run.Phase("PREC_SRC_SS_SIG_EVENT");
            await InsertSsEventAsync(run.Conn, run.Tx, run.SigId, storeId, null, run.RecordingTime, h, run.Profile, run.Ct,
                                     seqForFallback: k);
            run.DetailCount++;
        }
    }

    /// <summary>
    /// 각 Signal_N.wav 는 파일명 숫자 N = 이벤트의 EventID 로 짝지어진다 (AAS 실측:
    /// ModelPreciseAnalysis.cpp:5023 "Signal_%d.wav" ← m_lEventID). 위치가 아니라
    /// EventID 로 매칭하므로 WAV/이벤트 개수·정렬이 달라도 어긋나지 않는다.
    /// </summary>
    private static async Task InsertMatchedEventsAsync(ExtractItemRun run, List<string> wavs, List<SdEvent> events)
    {
        var evById = new Dictionary<long, SdEvent>();
        foreach (var ev in events) evById[ev.EventID] = ev;

        var seenEvStart = new HashSet<long>();
        int idx = 0;
        foreach (var wav in wavs)
        {
            run.Ct.ThrowIfCancellationRequested();
            idx++;
            long sigNo = ParseSignalNumber(wav);
            if (sigNo < 0 || !evById.TryGetValue(sigNo, out var ev))
            {
                run.Skipped++;   // 짝 이벤트 없는 WAV → 이관 대상 아님
                continue;
            }
            long evStart = NormalizeDayOffsetMicros(ev.StartTime);
            if (!seenEvStart.Add(evStart)) { run.Skipped++; continue; }  // 같은 시작시각 이벤트 중복

            run.Phase($"EXTRACT_DATA_STORE ({idx}/{wavs.Count})");
            int storeId = await InsertDataStoreAsync(run.Conn, run.Tx, wav, DataTypeSs, run.Ct); run.DataCount++;
            var h = WavHeader.TryRead(wav);

            run.Phase("PREC_SRC_SS_SIG_EVENT");
            int eventId = await InsertSsEventAsync(run.Conn, run.Tx, run.SigId, storeId, ev, run.RecordingTime, h, run.Profile, run.Ct);
            run.DetailCount++;

            await InsertSegmentsAsync(run, eventId, ev);
        }
    }

    /// <summary>이벤트의 세그먼트를 넣는다. 같은 시작시각 세그먼트는 한 번만.</summary>
    private static async Task InsertSegmentsAsync(ExtractItemRun run, int eventId, SdEvent ev)
    {
        if (ev.Segments.Count == 0) return;

        run.Phase($"PREC_SRC_SS_SIG_SEGMENT ({ev.Segments.Count})");
        var seenSegStart = new HashSet<long>();
        foreach (var seg in ev.Segments)
        {
            if (!seenSegStart.Add(NormalizeDayOffsetMicros(seg.StartTime))) continue; // 세그먼트 시작 중복 제거
            // [찾기:시각열] 세그먼트 .lst 값은 자정 offset μs 다 — 부모 이벤트와 같은 날짜를 붙여
            //   START/END_DATETIME(절대 벽시계)으로 넣는다.
            await InsertSsSegmentAsync(run.Conn, run.Tx, eventId, seg, run.RecordingTime, run.Profile, run.Ct);
        }
    }

    /// <summary>WAV 가 옵션의 최대 크기(MaxWavBytes)를 넘는지 판정한다. 0(무제한)이거나 접근 실패 시 false.</summary>
    /// <param name="path">검사할 파일 경로.</param>
    /// <param name="opt">최대 크기 기준을 담은 옵션.</param>
    /// <returns>제한을 초과하면 true(제외 대상).</returns>
    private static bool TooBig(string path, ExtractOptions opt)
    {
        if (opt.MaxWavBytes <= 0) return false;
        try { return new FileInfo(path).Length > opt.MaxWavBytes; }
        catch { return false; }
    }

    /// <summary>"Signal_123.wav" → 123 (파일명 접미 숫자 = 이벤트 EventID). 파싱 실패 시 -1.</summary>
    private static long ParseSignalNumber(string wavPath)
    {
        var name = Path.GetFileNameWithoutExtension(wavPath);   // "Signal_123"
        int us = name.LastIndexOf('_');
        if (us < 0 || us + 1 >= name.Length) return -1;
        return long.TryParse(name.AsSpan(us + 1), out var n) ? n : -1;
    }
}
