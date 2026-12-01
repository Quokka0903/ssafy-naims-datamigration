using System.Data;
using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.ExtractRaw.Services.ExtractMigrationExecutor;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>
/// 발췌 원음 이관의 INSERT 문(<see cref="ExtractMigrationExecutor"/> 에서 분리).
/// PREC_SRC_SIG · PREC_SRC_COLLECT_SUPPLEMENT · EXTRACT_DATA_STORE · PREC_SRC_NB_SIG ·
/// PREC_SRC_SS_SIG_EVENT · PREC_SRC_SS_SIG_SEGMENT 한 행씩. 모두 호출자의 트랜잭션 안에서 실행한다.
/// 손으로 쓴 INSERT 는 InsertColumnAuditTests 가 타겟 스키마와 대조한다.
/// </summary>
internal static class ExtractRowInserter
{
    /// <summary>시각 열 꼴을 재는 표 이름 — SSOT <c>ssTimeColumns.tables</c> 와 같아야 한다.</summary>
    private const string EventTable = "PREC_SRC_SS_SIG_EVENT";
    private const string SegmentTable = "PREC_SRC_SS_SIG_SEGMENT";

    // [찾기:시각열]
    /// <summary>
    /// 시작·끝 시각 파라미터(<c>@st</c>·<c>@ed</c>)를 타겟의 시각 열 꼴에 맞춰 바인딩한다.
    ///
    /// <para>절대 시각 꼴이면 기준 날짜 + 자정 offset μs 를 <c>datetime2(7)</c> 로 넣고,
    /// 옛 꼴이면 자정 offset μs 를 <c>bigint</c> 그대로 넣는다. 레거시 .lst 가 주는 값은 늘 후자이므로
    /// <b>변환은 여기 한 곳에서만</b> 일어난다. 두 꼴이 다 있으면 호출부가 이미 중단된다
    /// (<c>TargetProfile.SsTimeColumn</c>).</para>
    /// </summary>
    private static void BindSsTime(
        SqlCommand cmd, TargetProfile profile, string table, DateTime dateBasis, long startUs, long endUs)
    {
        if (profile.SsTimeIsAbsolute(table))
        {
            SqlTime.AddDateTime2(cmd, "@st", SqlTime.FromDayOffsetMicros(dateBasis, startUs));
            SqlTime.AddDateTime2(cmd, "@ed", SqlTime.FromDayOffsetMicros(dateBasis, endUs));
            return;
        }
        cmd.Parameters.AddWithValue("@st", startUs);
        cmd.Parameters.AddWithValue("@ed", endUs);
    }

    // ── INSERT 구현 ──────────────────────────────────────────────

    /// <summary>
    /// 이관 트리의 루트인 PREC_SRC_SIG 1행을 넣고(DB write) 생성된 RECORD_ID 를 돌려준다.
    /// REF_EXT_SIG_ID = -1, IS_LEGACY = 1 로 이관 데이터임을 표시하고(EXT_SIG 미참조),
    /// RECORDING_* 은 보조정보(alg)에서, 없으면 폴더 추정 시각으로 채운다.
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="it">대상 항목(이름·경로·종류).</param>
    /// <param name="alg">보조정보 파싱 결과(없으면 null).</param>
    /// <param name="sampleRate">대표 WAV 헤더 샘플레이트(없으면 0).</param>
    /// <param name="recTime">녹음 시작 추정 시각(KST wall-clock).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <returns>삽입된 PREC_SRC_SIG 의 RECORD_ID.</returns>
    internal static async Task<int> InsertSigAsync(
        SqlConnection conn, SqlTransaction tx, ExtractItem it,
        AlgInfo? alg, int sampleRate, DateTime recTime,
        TargetProfile profile, CancellationToken ct)
    {
        // PREC_SRC_SIG_TYPE : 협대역 0 / 단주기 1 (기존 데이터 관례)
        int sigType = it.Kind == ExtractKind.NarrowBand ? 0 : 1;

        // [찾기:세대] 묶음 5 A: PROCESSING_STATE -> OPERATION_STATE 개명.
        //   이름을 박아 두면 신세대 DB 에서 INSERT 자체가 실패한다.
        string stateCol = profile.ResolveColumn("PREC_SRC_SIG", "PROCESSING_STATE");
        string sql = $@"
INSERT INTO PREC_SRC_SIG
( REF_EXT_SIG_ID, PREC_SRC_SIG_NAME, PREC_SRC_SIG_TYPE, SAMPLING_RATE,
  EXTRACT_DATETIME, EXTRACT_OPERATOR, {stateCol}, CHNG_DATETIME,
  COMMENT, DELETED, IS_TRAINING,
  RECORDING_DATETIME, RECORDING_SYSTEM, RECORDING_VESSEL, ACCESS_LEVEL, IS_LEGACY )
OUTPUT INSERTED.RECORD_ID
VALUES
( @refExt, @name, @type, @sr,
  @extDt, @op, @state, @chngDt,
  @comment, @deleted, @isTraining,
  @recDt, @recSys, @recVes, @accLvl, 1 );";

        using var cmd = new SqlCommand(sql, conn, tx);
        var now = DateTime.Now;

        // EXT_SIG 는 클라이언트가 복제 후 삭제하므로 이관 데이터는 -1 로 표시한다.
        cmd.Parameters.AddWithValue("@refExt", -1);
        cmd.Parameters.AddWithValue("@name", Trunc(it.ItemName, 150));
        // 묶음 5 B: PREC_SRC_SIG_TYPE +1 (협대역 0->1 / 단주기 1->2)
        cmd.Parameters.AddWithValue("@type",
            profile.Transform("PREC_SRC_SIG", "PREC_SRC_SIG_TYPE", sigType) ?? sigType);
        cmd.Parameters.AddWithValue("@state",
            profile.Transform("PREC_SRC_SIG", stateCol, 0) ?? 0);
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("PREC_SRC_SIG", "DELETED", 0) ?? (short)0));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        cmd.Parameters.AddWithValue("@accLvl",
            profile.Transform("PREC_SRC_SIG", "ACCESS_LEVEL", 0) ?? 0);
        cmd.Parameters.AddWithValue("@sr", sampleRate);
        // [찾기:시각정밀도] 시각은 datetime2(7) 로 명시해 넘긴다 — 타입을 비우면 1/300초로 깎인다(SqlTime).
        SqlTime.AddDateTime2(cmd, "@extDt", recTime);
        cmd.Parameters.AddWithValue("@op", "MIGRATION");
        SqlTime.AddDateTime2(cmd, "@chngDt", now);
        cmd.Parameters.AddWithValue("@comment", (object?)Trunc(it.ItemPath, 1000) ?? DBNull.Value);
        var meta = ResolveRecordingMeta(it, alg, recTime);
        it.MigMetaSource = meta.Source;
        var (recSys, recDt, recVes) = (meta.System, meta.DateTime, meta.Vessel);

        SqlTime.AddDateTime2(cmd, "@recDt", recDt);
        cmd.Parameters.AddWithValue("@recSys", (object?)Trunc(recSys, 30) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@recVes", (object?)Trunc(recVes, 45) ?? DBNull.Value);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// 보조정보.alg 파일 전체를 바이너리로 읽어 PREC_SRC_COLLECT_SUPPLEMENT 1행으로 넣는다(파일 IO + DB write).
    /// 파일 읽기에 실패하면 삽입을 건너뛰고 0 을 돌려준다(보조정보는 선택 항목).
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="sigId">부모 PREC_SRC_SIG 의 RECORD_ID.</param>
    /// <param name="algPath">읽어 저장할 .alg 파일 경로.</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <returns>삽입한 행 수(성공 1, 파일 읽기 실패 0).</returns>
    internal static async Task<int> InsertSupplementAsync(
        SqlConnection conn, SqlTransaction tx, int sigId, string algPath,
        AlgInfo? alg, TargetProfile profile, CancellationToken ct)
    {
        byte[] data;
        try { data = await File.ReadAllBytesAsync(algPath, ct); }
        catch { return 0; }

        const string Sql = @"
INSERT INTO PREC_SRC_COLLECT_SUPPLEMENT
( REF_PREC_SRC_SIG_ID, DET_SONAR, MISSION_SEA_AREA, SUPPLEMENT_DATA,
  IS_TRAINING, CHNG_DATETIME, DELETED )
VALUES ( @sig, @detSonar, @seaArea, @data, @isTraining, @chngDt, @deleted );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.CommandTimeout = 300;
        cmd.Parameters.AddWithValue("@sig", sigId);
        var p = cmd.Parameters.Add("@data", SqlDbType.VarBinary, -1);
        p.Value = data;
        SqlTime.AddDateTime2(cmd, "@chngDt", DateTime.Now);
        // [찾기:보조정보코덱] 2009 = 로그시트/.alg 원본 바이트 표식(11번 D2). 1 로 두면
        //   클라이언트가 UOTUSUB 코덱으로 .alg 를 파싱해 깨진다.
        cmd.Parameters.AddWithValue("@detSonar", profile.SupplementDetSonar);
        cmd.Parameters.AddWithValue("@seaArea", profile.SeaAreaCode(alg?.MissionSeaArea));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("PREC_SRC_COLLECT_SUPPLEMENT", "DELETED", 0) ?? (short)0));

        await cmd.ExecuteNonQueryAsync(ct);
        return 1;
    }

    /// <summary>WAV 바이너리를 공용 저장소에 넣고 RECORD_ID 를 돌려준다.</summary>
    /// <remarks>
    /// 파일 IO + DB write. IS_BLOB 은 DATA_LENGTH 기반 계산 컬럼이라 INSERT 목록에서 제외한다.
    /// 대용량(FILESTREAM) 대비로 CommandTimeout 을 900초로 늘린다.
    /// WAV 읽기 실패 시 IOException 을 던져 호출부 트랜잭션이 롤백되게 한다.
    /// </remarks>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="wavPath">읽어 저장할 WAV 파일 경로.</param>
    /// <param name="dataType">저장소 구분값(협대역 wav_nb / 단주기 wav_ss_event).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <returns>삽입된 EXTRACT_DATA_STORE 의 RECORD_ID.</returns>
    internal static async Task<int> InsertDataStoreAsync(
        SqlConnection conn, SqlTransaction tx, string wavPath, string dataType, CancellationToken ct)
    {
        byte[] data;
        try { data = await File.ReadAllBytesAsync(wavPath, ct); }
        catch (Exception ex) { throw new IOException($"WAV 읽기 실패: {wavPath}", ex); }

        // IS_BLOB 은 계산 컬럼이므로 INSERT 목록에서 제외한다.
        //   IS_BLOB = (DATA_LENGTH >= 10,485,760) → 10MB 이상이면 자동으로 1
        // DATA_LENGTH 만 정확히 넣으면 DB 가 산출한다.
        const string Sql = @"
INSERT INTO EXTRACT_DATA_STORE ( DATA_TYPE, DATA, DATA_LENGTH )
OUTPUT INSERTED.RECORD_ID
VALUES ( @type, @data, @len );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.CommandTimeout = 900;   // FILESTREAM 대용량 대비
        cmd.Parameters.AddWithValue("@type", dataType);
        var p = cmd.Parameters.Add("@data", SqlDbType.VarBinary, -1);
        p.Value = data;
        cmd.Parameters.AddWithValue("@len", (long)data.Length);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// 협대역 상세행 PREC_SRC_NB_SIG 1행을 넣는다(DB write). SIG 와 DATA_STORE 를 연결하고
    /// 추출 시작/끝 시각을 기록한다. LOFAR/DEMON 주파수는 참고용으로 START=0, END=나이퀴스트(fs/2).
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="sigId">부모 PREC_SRC_SIG 의 RECORD_ID.</param>
    /// <param name="storeId">연결할 EXTRACT_DATA_STORE 의 RECORD_ID.</param>
    /// <param name="start">추출 시작 시각(KST wall-clock).</param>
    /// <param name="end">추출 종료 시각(WAV 길이가 없으면 start 와 동일).</param>
    /// <param name="sampleRate">샘플레이트(나이퀴스트 산출용, 0 이면 주파수 0).</param>
    /// <param name="profile">타겟 세대 — DELETED·IS_TRAINING 의 '정상' 값이 세대마다 다르다.</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    internal static async Task InsertNbSigAsync(
        SqlConnection conn, SqlTransaction tx, int sigId, int storeId,
        DateTime start, DateTime end, int sampleRate, TargetProfile profile, CancellationToken ct)
    {
        // 주파수는 참고용 — 나이퀴스트(fs/2) 로 채운다(기존 데이터 관례).
        float nyquist = sampleRate > 0 ? sampleRate / 2f : 0f;

        const string Sql = @"
INSERT INTO PREC_SRC_NB_SIG
( REF_PREC_SRC_SIG_ID, REF_EXTRACT_DATA_STORE_ID,
  EXTRACT_START_DATETIME, EXTRACT_END_DATETIME,
  LOFAR_START_FREQ, LOFAR_END_FREQ, DEMON_START_FREQ, DEMON_END_FREQ,
  IS_TRAINING, CHNG_DATETIME, DELETED )
VALUES ( @sig, @store, @st, @ed, 0, @nyq, 0, @nyq, @isTraining, @chngDt, @deleted );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.Parameters.AddWithValue("@sig", sigId);
        cmd.Parameters.AddWithValue("@store", storeId);
        SqlTime.AddDateTime2(cmd, "@st", start);
        SqlTime.AddDateTime2(cmd, "@ed", end);
        cmd.Parameters.AddWithValue("@nyq", nyquist);
        SqlTime.AddDateTime2(cmd, "@chngDt", DateTime.Now);
        // [찾기:세대] 1차 반영(32cf14e)이 SSOT 에 PREC_SRC_NB_SIG.DELETED 규칙({0:1,1:2})을 적고도
        //   여기 SQL 의 리터럴 0 을 그대로 두었다 — 신세대에서 협대역 발췌 행이 전부 DELETED=0
        //   (결함 표식)으로 들어갔다. 형제 표(PREC_SRC_SIG·SS_SIG_EVENT·SUPPLEMENT)와 같은 길로 낸다.
        //   InsertColumnAuditTests 가 "규칙 있는 열에 리터럴 금지" 로 이 자리를 지킨다.
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("PREC_SRC_NB_SIG", "DELETED", 0) ?? (short)0));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// 단주기 이벤트행 PREC_SRC_SS_SIG_EVENT 1행을 넣고(DB write) 생성된 RECORD_ID 를 돌려준다.
    ///
    /// <para>[찾기:시각열] <b>START/END_DATETIME 은 절대 벽시계다</b>(datetime2(7)). 종전 열
    /// <c>START/END_MICROSEC</c>(KST 자정 기준 offset μs)은 2026-11-05 에 삭제됐다
    /// (NAIMS2 <c>dbdd_align_261105/50_DropLegacyTimeColumns.sql</c>). 레거시 .lst 값은 여전히
    /// 자정 offset μs 라 <c>recTime</c> 의 <b>날짜</b>를 붙여 절대 시각으로 만든다.
    /// 길이 열 <c>EVENT_LENGTH_MICROSEC</c> 는 시각이 아니라 길이여서 μs 그대로 남아 있다.</para>
    ///
    /// <para>유니크 인덱스도 같이 옮겨갔다 — <c>UX_PREC_SRC_SS_SIG_EVENT__SIG_START</c> =
    /// (REF_PREC_SRC_SIG_ID, <b>START_DATETIME</b>). 그 열은 NULL 허용·DEFAULT 없음이고
    /// SQL Server 유니크 인덱스는 NULL 을 같은 값으로 보므로, <b>비워 두면 같은 부모의 두 번째 행부터
    /// 중복 키로 실패</b>한다. 반드시 채운다.</para>
    ///
    /// ev 가 있으면 .lst 실측 시각·검출타입·수동/자동을, 없으면(폴백) WAV 길이로 최소 정보만 구성한다.
    /// 폴백 시 여러 WAV 가 같은 recTime 을 공유해 (SIG_ID, START_DATETIME) 유니크를 위반하지 않도록
    /// seqForFallback 만큼 시작 시각을 어긋낸다(1 μs = 10 틱 — datetime2(7) 로 표현된다).
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="sigId">부모 PREC_SRC_SIG 의 RECORD_ID.</param>
    /// <param name="storeId">연결할 EXTRACT_DATA_STORE 의 RECORD_ID(NOT NULL).</param>
    /// <param name="ev">이벤트 메타(없으면 null → 폴백 경로).</param>
    /// <param name="recTime">녹음 시작 추정 시각(자정 기준 계산의 날짜 기준).</param>
    /// <param name="wh">WAV 헤더(폴백 길이·샘플레이트).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <param name="seqForFallback">폴백 시 시작 μs 충돌 방지용 순번 오프셋.</param>
    /// <returns>삽입된 이벤트행의 RECORD_ID(세그먼트 부모 키).</returns>
    internal static async Task<int> InsertSsEventAsync(
        SqlConnection conn, SqlTransaction tx, int sigId, int storeId,
        SdEvent? ev, DateTime recTime, WavHeaderInfo wh, TargetProfile profile, CancellationToken ct,
        int seqForFallback = 0)
    {
        // 레거시 .lst 값은 KST 자정 기준 offset μs 다. 아래에서 recTime 의 날짜를 붙여
        //   START/END_DATETIME(절대 벽시계)으로 만든다. 길이(EVENT_LENGTH_MICROSEC)는 μs 그대로다.
        long startUs, endUs;
        float lenUs;
        int detType, manual;
        DateTime sigStart;

        if (ev != null)
        {
            startUs = NormalizeDayOffsetMicros(ev.StartTime);
            endUs   = NormalizeDayOffsetMicros(ev.EndTime);
            if (endUs < startUs) endUs = startUs;
            lenUs   = ev.EventLength > 0 ? ev.EventLength : (endUs - startUs);
            // [찾기:세대] 규격 E22 = 1 AI · 2 TR · 4 Unknown. 0 은 규격 밖이고
            //   클라이언트가 「결함(0)」으로 전시한다 — 값표는 enumDomains(SSOT)에 있다.
            detType = profile.CoerceFromText("PREC_SRC_SS_SIG_EVENT", "DETECTING_TYPE", ev.DetectingType);
            manual  = ev.ManualOrAuto ? 1 : 0;
            sigStart = SqlTime.FromDayOffsetMicros(recTime, startUs);
        }
        else
        {
            // 이벤트 정보가 없으면 WAV 길이로 최소 정보만 구성한다.
            // 같은 recTime 이 여러 WAV 에 중복되면 (SIG_ID, START_DATETIME) 유니크 위반이 되므로
            // WAV 순번(seqForFallback)만큼 μs 를 어긋내어 충돌을 피한다(100 ns 틱으로 남는다).
            startUs = ToDayOffsetMicros(recTime) + seqForFallback;
            long durUs = (long)Math.Round(Math.Max(0, wh.AudioLengthSec) * 1_000_000.0);
            endUs = startUs + durUs;
            lenUs = durUs;
            // 이벤트 정보가 없으면 탐지종류를 알 수 없다 → 규격의 미상(E22 = 4).
            //   0 은 "코드가 값을 안 넣었다" 는 결함 표식이라 쓰면 안 된다.
            detType = profile.Coerce("PREC_SRC_SS_SIG_EVENT", "DETECTING_TYPE", null);
            manual = 0;
            sigStart = recTime;
        }

        // [찾기:시각열] 열 이름·단위는 타겟에서 잰 꼴을 따른다 — 박아 두면 다른 쪽 환경에서 INSERT 가 실패한다.
        string ssStartCol = profile.SsTimeColumn(EventTable, start: true);
        string ssEndCol = profile.SsTimeColumn(EventTable, start: false);
        string sql = $@"
INSERT INTO PREC_SRC_SS_SIG_EVENT
( REF_PREC_SRC_SIG_ID, {ssStartCol}, {ssEndCol}, EVENT_LENGTH_MICROSEC,
  DETECTING_TYPE, MANUAL_AUTO, SIG_START_DATETIME, CHNG_DATETIME,
  DELETED, IS_TRAINING, REF_EXTRACT_DATA_STORE_ID, SAMPLING_RATE )
OUTPUT INSERTED.RECORD_ID
VALUES ( @sig, @st, @ed, @len, @dt, @man, @sigSt, @chngDt, @deleted, @isTraining, @store, @sr );";

        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@sig", sigId);
        BindSsTime(cmd, profile, EventTable, recTime, startUs, endUs);
        cmd.Parameters.AddWithValue("@len", lenUs);
        cmd.Parameters.AddWithValue("@dt", detType);
        // 묶음 5 C: MANUAL_AUTO +1 (0~1 -> 1~2)
        cmd.Parameters.AddWithValue("@man",
            profile.Transform("PREC_SRC_SS_SIG_EVENT", "MANUAL_AUTO", manual) ?? manual);
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("PREC_SRC_SS_SIG_EVENT", "DELETED", 0) ?? (short)0));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        SqlTime.AddDateTime2(cmd, "@sigSt", sigStart);
        SqlTime.AddDateTime2(cmd, "@chngDt", DateTime.Now);
        cmd.Parameters.AddWithValue("@store", storeId);
        cmd.Parameters.AddWithValue("@sr", wh.SampleRate);

        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
    }

    /// <summary>
    /// 이벤트 하위 세그먼트행 PREC_SRC_SS_SIG_SEGMENT 1행을 넣는다(DB write).
    ///
    /// <para>[찾기:시각열] 이벤트와 같다 — 레거시 .lst 값은 자정 offset μs 이고 타겟 열은
    /// <c>START/END_DATETIME</c>(절대 벽시계, datetime2(7))이다. 세그먼트는 날짜를 스스로 갖지 않으므로
    /// 부모와 같은 기준 날짜(<paramref name="dateBasis"/>)를 받아 쓴다. 끝이 시작보다 앞서면 시작으로 보정한다.
    /// 유니크 인덱스 <c>UX_PREC_SRC_SS_SIG_SEGMENT__EV_START</c> = (부모, <b>START_DATETIME</b>) 이라
    /// 이 열을 비우면 같은 부모의 두 번째 행부터 중복 키로 실패한다.</para>
    ///
    /// LDA 좌표·검출타입·주파수(START/END/CENTER/BANDWIDTH)·프레임수·변조모드 등 상세 특성을 함께 저장한다.
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="tx">호출부 항목 트랜잭션.</param>
    /// <param name="eventId">부모 PREC_SRC_SS_SIG_EVENT 의 RECORD_ID.</param>
    /// <param name="seg">저장할 세그먼트 메타.</param>
    /// <param name="dateBasis">자정 offset 에 붙일 기준 날짜(부모 이벤트와 같은 recTime).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    internal static async Task InsertSsSegmentAsync(
        SqlConnection conn, SqlTransaction tx, int eventId, SdSegment seg, DateTime dateBasis,
        TargetProfile profile, CancellationToken ct)
    {
        long st = NormalizeDayOffsetMicros(seg.StartTime);
        long ed = NormalizeDayOffsetMicros(seg.EndTime);
        if (ed < st) ed = st;
        float len = seg.Length > 0 ? seg.Length : (ed - st);

        // [찾기:시각열] 이벤트와 같다 — 이름·단위를 타겟에서 잰 꼴로 고른다.
        string ssStartCol = profile.SsTimeColumn(SegmentTable, start: true);
        string ssEndCol = profile.SsTimeColumn(SegmentTable, start: false);
        string sql = $@"
INSERT INTO PREC_SRC_SS_SIG_SEGMENT
( REF_PREC_SRC_SS_SIG_EVENT_ID, {ssStartCol}, {ssEndCol}, SEGMENT_LENGTH_MICROSEC,
  LDA_X, LDA_Y, DETECT_TYPE, FRAME_COUNT, START_FREQ, END_FREQ,
  MODE, CENTER_FREQ, BANDWIDTH, IS_TRAINING )
VALUES ( @ev, @st, @ed, @len, @x, @y, @dt, @fc, @sf, @ef, @mode, @cf, @bw, @isTraining );";

        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("@ev", eventId);
        BindSsTime(cmd, profile, SegmentTable, dateBasis, st, ed);
        cmd.Parameters.AddWithValue("@len", len);
        cmd.Parameters.AddWithValue("@x", (float)seg.LDAx);
        cmd.Parameters.AddWithValue("@y", (float)seg.LDAy);
        // [찾기:세대] 규격 E23 영역으로 정규화 — 리더가 모른 0 은 미상(4)으로.
        //   영역 밖 값은 예외로 드러낸다(조용히 적재하면 「결함(값)」으로 전시된다).
        cmd.Parameters.AddWithValue("@dt",
            profile.Coerce("PREC_SRC_SS_SIG_SEGMENT", "DETECT_TYPE", seg.DetectingType));
        cmd.Parameters.AddWithValue("@fc", seg.FrameCount);
        cmd.Parameters.AddWithValue("@sf", (float)seg.StartFreq);
        cmd.Parameters.AddWithValue("@ef", (float)seg.EndFreq);
        // 묶음 5 E20: MODE 0 -> 128. 그 밖(128/129 등)은 그대로 통과한다.
        cmd.Parameters.AddWithValue("@mode",
            profile.Transform("PREC_SRC_SS_SIG_SEGMENT", "MODE", seg.Modulation) ?? seg.Modulation);
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        cmd.Parameters.AddWithValue("@cf", (float)seg.CenterFreq);
        cmd.Parameters.AddWithValue("@bw", (float)seg.BandWidth);

        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── 보조 ─────────────────────────────────────────────────────

    /// <summary>
    /// PREC_SRC_SIG_NAME 중복 여부를 조회한다(읽기 전용). 중복 스킵 판정에 쓰인다.
    /// 예외를 삼키지 않고 호출부로 올려 "중복 아님" 오인에 의한 중복 INSERT 를 막는다.
    /// </summary>
    /// <param name="conn">열린 연결.</param>
    /// <param name="name">조회할 항목 이름(150자로 잘라 비교).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <returns>같은 이름의 행이 있으면 true.</returns>
    internal static async Task<bool> ExistsAsync(SqlConnection conn, string name, CancellationToken ct)
    {
        // 오류를 삼켜 false 를 돌려주면 "중복 아님"으로 오인해 중복 INSERT 가 된다.
        // 예외는 호출부(항목별 try/catch)로 그대로 올려 실패를 드러낸다.
        using var cmd = new SqlCommand(
            "SELECT COUNT(*) FROM PREC_SRC_SIG WHERE PREC_SRC_SIG_NAME = @n", conn);
        cmd.Parameters.AddWithValue("@n", Trunc(name, 150));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    /// <summary>DB 컬럼 길이에 맞춰 문자열을 max 자로 자른다(초과 시 앞에서 자름, 이하면 원본 그대로).</summary>
    // [NAIMS-ISSUE:CHAR-PADDING] 이 경로의 문자열은 파일 트리·고정폭 바이너리 레코드에서 온다.
    //   각 리더가 이미 Trim 하지만, DB 로 나가는 문이 여기 하나이므로 여기서도 같은 규칙을 태운다
    //   (리더가 하나 늘 때마다 오염 가능성이 하나 느는 구조를 만들지 않기 위해서다).
    //   자르기 <b>전에</b> 떼야 폭을 패딩으로 낭비하지 않는다.
    internal static string Trunc(string s, int max)
    {
        var t = LegacyText.Normalize(s);
        return t.Length > max ? t.Substring(0, max) : t;
    }
}
