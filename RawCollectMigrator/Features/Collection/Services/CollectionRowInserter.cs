using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.Collection.Services;

/// <summary>
/// 수집 원음 이관의 INSERT 문(<see cref="MigrationExecutor"/> 에서 분리).
/// RAW_COLLECT_SIG · RAW_COLLECT_SUPPLEMENT · RAW_SCHANNEL_INFO 한 행씩, 호출자의 트랜잭션 안에서 실행한다.
/// 손으로 쓴 INSERT 는 InsertColumnAuditTests 가 타겟 스키마와 대조한다.
/// </summary>
internal static class CollectionRowInserter
{
    /// <summary>
    /// RAW_SIG_NAME 기준으로 이미 이관된 임무폴더인지 확인.
    /// [NAIMS-ISSUE:DUP-CHECK-SWALLOW] 예외를 삼켜 false("미이관")로 답하면 안 된다 —
    /// DB 순단 한 번에 멱등 장치가 무력화되어 같은 폴더가 중복 적재된다.
    /// 조회에 실패하면 예외를 올려 해당 폴더를 "오류"로 남기고 넘어간다.
    /// </summary>
    internal static async Task<bool> ExistsAsync(SqlConnection conn, string missionName, CancellationToken ct)
    {
        using var cmd = new SqlCommand(
            "SELECT COUNT(*) FROM RAW_COLLECT_SIG WHERE RAW_SIG_NAME = @n", conn);
        cmd.Parameters.AddWithValue("@n", Truncate(missionName, 150));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    // [NAIMS-ISSUE:CHAR-PADDING] DB 로 나가는 문자열은 예외 없이 LegacyText 를 거친다.
    //   자르기 전에 후행 패딩을 떼야 폭을 낭비하지 않는다.
    internal static string Truncate(string s, int max)
    {
        var t = LegacyText.Normalize(s);
        return t.Length > max ? t.Substring(0, max) : t;
    }

    internal static async Task<int> InsertRawCollectSigAsync(
        SqlConnection conn, SqlTransaction tx, CollectionRow row, AlgInfo? alg,
        TargetProfile profile, CancellationToken ct)
    {
        // 매핑 규칙 (사용자 지정):
        //   RAW_SIG_TYPE   = 1 (고정)
        //   RECORDING_*    ← 보조정보.alg 파싱 (없으면 폴더 LastWriteTime/ETC/"")
        //   LINKED_PATH    = 0 (enum 기본값 — 소스에 없는 신규 DB 자체 메타)
        //   LINKED_MEDIA   = 'Y' (사용자 지정)
        //   IS_LEGACY      = 1 (레거시 이관 데이터)
        const string Sql = @"
INSERT INTO RAW_COLLECT_SIG
( RAW_SIG_NAME, RAW_SIG_TYPE, RECORDING_DATETIME, RECORDING_SYSTEM, RECORDING_VESSEL,
  IMPORT_DATETIME, MISSION_OPERATOR, MISSION_DATETIME, PROCESSING_STATE, ACCESS_LEVEL,
  FILE_SIZE, LINKED_PATH, LINKED_MEDIA, CHNG_DATETIME, COMMENT, DELETED, IS_TRAINING, IS_LEGACY )
OUTPUT INSERTED.RECORD_ID
VALUES
( @name, @sigType, @recDt, @recSys, @recVessel,
  @impDt, @missOp, @missDt, @procState, @accLvl,
  @fileSize, @linkPath, @linkMedia, @chngDt, @comment, @deleted, @isTraining, @isLegacy );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        var now = DateTime.Now;

        DateTime recDt = alg?.RecordingDateTime
                      ?? (row.LastWriteTime == DateTime.MinValue ? now : row.LastWriteTime);
        string recSys = TruncateText(alg?.RecordingSystemMapped ?? "ETC", 30);
        string recVessel = TruncateText(alg?.DetVesselName ?? "", 45);
        DateTime missDt = alg?.RecordingDateTime
                       ?? (row.LastWriteTime == DateTime.MinValue ? now : row.LastWriteTime);

        cmd.Parameters.AddWithValue("@name", TruncateText(row.MissionName, 150));
        cmd.Parameters.AddWithValue("@sigType", 1);
        // [찾기:시각정밀도] 시각은 datetime2(7) 로 명시해 넘긴다 — 타입을 비우면 1/300초로 깎인다(SqlTime).
        SqlTime.AddDateTime2(cmd, "@recDt", recDt);
        cmd.Parameters.AddWithValue("@recSys", recSys);
        cmd.Parameters.AddWithValue("@recVessel", recVessel);
        SqlTime.AddDateTime2(cmd, "@impDt", now);
        cmd.Parameters.AddWithValue("@missOp", (object)DBNull.Value);
        SqlTime.AddDateTime2(cmd, "@missDt", missDt);
        // [찾기:세대] 종전 0-based 리터럴을 세대 규약으로 환산한다.
        //   묶음 5 A: PROCESSING_STATE 0->1 / B: ACCESS_LEVEL 0->1 (신세대).
        //   구세대에서는 Transform 이 아무것도 하지 않으므로 0 그대로 들어간다.
        cmd.Parameters.AddWithValue("@procState",
            profile.Transform("RAW_COLLECT_SIG", "PROCESSING_STATE", 0) ?? 0);
        cmd.Parameters.AddWithValue("@accLvl",
            profile.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", 0) ?? 0);
        cmd.Parameters.AddWithValue("@fileSize", TruncateText(FormatBytesShort(row.TotalSizeBytes), 10));
        cmd.Parameters.AddWithValue("@linkPath", 0);         // enum int (기본값 0, 필요 시 조정)
        cmd.Parameters.AddWithValue("@linkMedia", "Y");      // varchar(1) 'Y' 고정
        SqlTime.AddDateTime2(cmd, "@chngDt", now);
        cmd.Parameters.AddWithValue("@comment", (object)TruncateText(row.MissionFolderPath, 1000));
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("RAW_COLLECT_SIG", "DELETED", 0) ?? (short)0));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        cmd.Parameters.AddWithValue("@isLegacy", true);       // bit — 레거시 이관 데이터

        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt32(result);
    }

    internal static async Task<int> InsertSupplementAsync(
        SqlConnection conn, SqlTransaction tx, int refCollectSigId, string algPath,
        AlgInfo? alg, TargetProfile profile, CancellationToken ct)
    {
        // [NAIMS-ISSUE:SUPPLEMENT-READ-SWALLOW] 읽기 실패를 0 으로 삼키면 폴더는 「완료」로 남는데 SUPPLEMENT 가 없고,
        //   중복 건너뛰기(RAW_SIG_NAME) 때문에 재실행해도 다시 채워지지 않는다 — 영구 누락이다.
        //   WAV 와 같이 예외로 올려 이 폴더를 롤백·「실패」로 남기고, 원인(잠김·권한)을 해결한 뒤 재실행하게 한다.
        byte[] algBytes;
        try { algBytes = await File.ReadAllBytesAsync(algPath, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            throw new IOException($"보조정보.alg 읽기 실패: {algPath}", ex);
        }

        // RAW_COLLECT_SUPPLEMENT (7월본): ROWGUID NOT NULL (DEFAULT newid())
        const string Sql = @"
INSERT INTO RAW_COLLECT_SUPPLEMENT
( REF_RAW_COLLECT_SIG_ID, DET_SONAR, MISSION_SEA_AREA, SUPPLEMENT_DATA,
  CHNG_DATETIME, DELETED, IS_TRAINING, ROWGUID )
VALUES
( @refId, @detSonar, @seaArea, @data, @chngDt, @deleted, @isTraining, NEWID() );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.Parameters.AddWithValue("@refId", refCollectSigId);
        // [찾기:보조정보코덱] DET_SONAR 는 enum 이 아니라 <b>blob 코덱 선택자</b>다(11번 D2).
        //   우리가 싣는 SUPPLEMENT_DATA 는 레거시 .alg 원본 바이트다. 클라이언트는
        //   DET_SONAR=2009 인 행만 LogSheetFileReader(레거시 레이아웃)로 읽고,
        //   그 밖은 UOTUSUB 코덱으로 읽는다 — 1 로 두면 .alg 를 엉뚱한 코덱으로 파싱해 깨진다.
        //   ENUM D단계 변환 SQL 도 2009 행을 두 열 모두 제외한다(실독 확인).
        cmd.Parameters.AddWithValue("@detSonar", profile.SupplementDetSonar);
        // MISSION_SEA_AREA 는 클라이언트 SeaAreaCode 와 같은 1기반이라 +1 하지 않는다.
        //   해역 이름을 못 얻으면 0(미상) — 1(동해)로 단정하지 않는다.
        cmd.Parameters.AddWithValue("@seaArea", profile.SeaAreaCode(alg?.MissionSeaArea));
        var p = cmd.Parameters.Add("@data", System.Data.SqlDbType.VarBinary, -1);
        p.Value = algBytes;
        SqlTime.AddDateTime2(cmd, "@chngDt", DateTime.Now);
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("RAW_COLLECT_SUPPLEMENT", "DELETED", 0) ?? (short)0));
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);

        await cmd.ExecuteNonQueryAsync(ct);
        return 1;
    }

    internal static async Task InsertSchannelInfoAsync(
        SqlConnection conn, SqlTransaction tx, int refCollectSigId, string wavPath,
        TargetProfile profile, CancellationToken ct)
    {
        // WAV 헤더 빠른 읽기 (sample rate, audio length sec)
        var wh = WavHeader.TryRead(wavPath);
        int sampleRate = wh.SampleRate;
        float lengthSec = wh.AudioLengthSec;

        // CHANNEL_AUDIO_FILE 은 varbinary(max) FILESTREAM — WAV 바이너리 자체를 삽입한다.
        // 파일 크기가 수백MB에 달할 수 있으므로 File.ReadAllBytes로 메모리 로드.
        //   (더 큰 파일 대비 SqlFileStream 스트리밍 도입은 Phase 2로 유예)
        byte[] wavBytes;
        try { wavBytes = await File.ReadAllBytesAsync(wavPath, ct); }
        catch (Exception ex)
        {
            throw new IOException($"WAV 파일 읽기 실패: {wavPath}", ex);
        }

        // RAW_SCHANNEL_INFO 스키마 (7월본):
        //   CHANNEL_AUDIO_FILE     varbinary(max) FILESTREAM NULL   ← WAV 바이너리
        //   ROWGUID                uniqueidentifier NOT NULL (DEFAULT newid())
        //   EXTRACT_NB_CNT/SS_CNT  int NULL
        const string Sql = @"
INSERT INTO RAW_SCHANNEL_INFO
( REF_RAW_COLLECT_SIG_ID, REF_RAW_FCHANNEL_INFO_ID, EXTRACT_NB_CNT, EXTRACT_SS_CNT,
  CHANNEL_AUDIO_FILE, SAMPLING_RATE, AUDIO_LENGTH, PROCESSING_STATE,
  CHNG_DATETIME, F_TARGET_COMMENT, SS_COMMENT, IS_TRAINING, DELETED, ROWGUID )
VALUES
( @refSig, NULL, 0, 0,
  @wavBytes, @sr, @lenSec, @procState,
  @chngDt, NULL, NULL, @isTraining, @deleted, NEWID() );";

        using var cmd = new SqlCommand(Sql, conn, tx);
        cmd.CommandTimeout = 600;  // 대용량 WAV 삽입 대비 10분
        cmd.Parameters.AddWithValue("@refSig", refCollectSigId);
        var pWav = cmd.Parameters.Add("@wavBytes", System.Data.SqlDbType.VarBinary, -1);
        pWav.Value = wavBytes;
        cmd.Parameters.AddWithValue("@sr", sampleRate);
        cmd.Parameters.AddWithValue("@lenSec", lengthSec);
        SqlTime.AddDateTime2(cmd, "@chngDt", DateTime.Now);
        // [찾기:세대] 묶음 5 A: RAW_SCHANNEL_INFO.PROCESSING_STATE 는 0->2 다(1->? 가 아니다 —
        //   종전 1 은 이 열에서 쓰이지 않아 규칙이 금지값으로 잡는다).
        cmd.Parameters.AddWithValue("@procState",
            profile.Transform("RAW_SCHANNEL_INFO", "PROCESSING_STATE", 0) ?? 0);
        cmd.Parameters.AddWithValue("@isTraining", profile.Default("IS_TRAINING") ?? 0);
        cmd.Parameters.AddWithValue("@deleted",
            (short)Convert.ToInt16(profile.Transform("RAW_SCHANNEL_INFO", "DELETED", 0) ?? (short)0));

        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── 유틸 ──────────────────────────────────────────────

    // [NAIMS-ISSUE:CHAR-PADDING] 위 Truncate 와 같은 이유 — 정규화 후 자른다.
    internal static string TruncateText(string s, int max)
    {
        var t = LegacyText.Normalize(s);
        return t.Length > max ? t.Substring(0, max) : t;
    }

    /// <summary>경로처럼 뒤쪽이 더 식별성 높은 문자열은 뒤에서 자른다.</summary>
    internal static string TruncateRight(string s, int max)
    {
        var t = LegacyText.Normalize(s);
        return t.Length > max ? t.Substring(t.Length - max) : t;
    }

    internal static string FormatBytesShort(long b)
    {
        if (b < 1024) return $"{b}";
        if (b < 1024L * 1024) return $"{b / 1024}K";
        if (b < 1024L * 1024 * 1024) return $"{b / 1024 / 1024}M";
        return $"{b / 1024 / 1024 / 1024}G";
    }
}
