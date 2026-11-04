using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.Collection.Services.CollectionRowInserter;
// 같은 이름의 DB→DB 사전 점검 보고서(DbToDb.Models.PreflightReport)와 구분한다.
using PreflightReport = RawCollectMigrator.Features.Collection.Models.PreflightReport;

namespace RawCollectMigrator.Features.Collection.Services;

/// <summary>
/// 선택된 CollectionRow들에 대해 RAW_COLLECT_SIG / RAW_COLLECT_SUPPLEMENT / RAW_SCHANNEL_INFO 삽입.
/// 각 임무폴더 단위로 트랜잭션 처리. 한 폴더 실패 시 해당 폴더만 롤백, 다음 폴더로 진행.
///
/// 타겟 스키마 실측(2026-07-21, NAIMS2 192.168.200.205):
///   - RECORD_ID 는 IDENTITY, FK 는 REF_RAW_COLLECT_SIG_ID → RAW_COLLECT_SIG.RECORD_ID 2건뿐
///   - DET_SONAR / MISSION_SEA_AREA 는 FK 가 아니라 단순 int NOT NULL
///   - SUPPLEMENT_DATA / CHANNEL_AUDIO_FILE 은 FILESTREAM → 반드시 트랜잭션 안에서 써야 한다
/// </summary>
public static class MigrationExecutor
{
    /// <summary>
    /// 실행 전 점검: 연결·테이블 접근·쓰기 권한·중복·파일 크기를 확인한다.
    /// </summary>
    public static async Task<PreflightReport> PreflightAsync(
        string connectionString,
        IEnumerable<CollectionRow> rows,
        MigrationOptions opt,
        CancellationToken ct = default)
    {
        var rep = new PreflightReport();
        var list = rows.ToList();

        try
        {
            // 세대가 섞인 DB 면 파일 점검까지 가지 않고 바로 돌려준다(진행 불가).
            if (!await CheckDatabaseAsync(connectionString, list, opt, rep, ct)) return rep;
        }
        catch (Exception ex)
        {
            rep.Errors.Add("DB 점검 실패: " + ex.Message);
        }

        CheckFiles(list, opt, rep);
        rep.CanProceed = rep.Errors.Count == 0;
        return rep;
    }

    /// <summary>DB 연결 · 타겟 세대 · 대상 테이블 · 쓰기 권한 · 중복을 차례로 본다.</summary>
    /// <returns>타겟 세대가 섞여 있어 더 볼 수 없으면 false.</returns>
    private static async Task<bool> CheckDatabaseAsync(
        string connectionString, List<CollectionRow> list, MigrationOptions opt, PreflightReport rep,
        CancellationToken ct)
    {
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        rep.Ok.Add($"DB 연결 성공 ({conn.DataSource} / {conn.Database})");

        // [찾기:세대] 타겟 세대를 먼저 재고 보고한다. 섞여 있으면 여기서 막는다 —
        //   원음 트랙은 CHECK 가 없어(실측) 틀린 값이 조용히 들어가므로 사전에 드러내야 한다.
        TargetProfile pfProfile;
        try
        {
            pfProfile = await TargetProfile.ProbeAsync(connectionString, null, ct);
            rep.Ok.Add($"타겟 스키마 세대: {pfProfile.Generation} " +
                       (pfProfile.Generation == SchemaGeneration.Final1
                        ? "(261103 종합묶음 1~7 적용됨)" : "(묶음 미적용 — 구세대)"));
        }
        catch (MixedSchemaGenerationException ex)
        {
            rep.Errors.Add(ex.Message);
            return false;
        }

        // 대상 테이블 존재 + 현재 건수
        foreach (var t in new[] { "RAW_COLLECT_SIG", "RAW_COLLECT_SUPPLEMENT", "RAW_SCHANNEL_INFO" })
        {
            using var cmd = new SqlCommand($"SELECT COUNT_BIG(*) FROM [{t}]", conn);
            var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            rep.Ok.Add($"{t} 접근 가능 — 현재 {n:N0}건");
        }

        await CheckInsertPermissionAsync(conn, pfProfile, rep, ct);
        await CheckDuplicatesAsync(conn, list, opt, rep, ct);
        return true;
    }

    /// <summary>쓰기 권한: 롤백되는 트랜잭션으로 확인.</summary>
    private static async Task CheckInsertPermissionAsync(
        SqlConnection conn, TargetProfile pfProfile, PreflightReport rep, CancellationToken ct)
    {
        try
        {
            using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            using (var cmd = new SqlCommand(
                "INSERT INTO RAW_COLLECT_SIG (RAW_SIG_NAME,RAW_SIG_TYPE,RECORDING_DATETIME,RECORDING_SYSTEM," +
                "RECORDING_VESSEL,IMPORT_DATETIME,MISSION_DATETIME,PROCESSING_STATE,ACCESS_LEVEL,FILE_SIZE," +
                "LINKED_PATH,LINKED_MEDIA,CHNG_DATETIME,DELETED,IS_TRAINING,IS_LEGACY) " +
                "VALUES ('__preflight__',1,SYSDATETIME(),'ETC','',SYSDATETIME(),SYSDATETIME()," +
                "@procState,@accLvl,'0',0,'Y',SYSDATETIME(),@deleted,@isTraining,1)",
                conn, tx))
            {
                // [찾기:세대] 시험 삽입도 그 DB 세대의 값으로 넣는다. 종전 0 리터럴을 쓰면
                //   CHECK 가 걸린 열에서는 "쓰기 권한 없음" 으로 오보하고, CHECK 가 없는 열에서는
                //   (실측: 이 세 표에는 CHECK 가 없다) 조용히 통과해 점검이 아무것도 보증하지 못한다.
                cmd.Parameters.AddWithValue("@procState",
                    pfProfile.Transform("RAW_COLLECT_SIG", "PROCESSING_STATE", 0) ?? 0);
                cmd.Parameters.AddWithValue("@accLvl",
                    pfProfile.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", 0) ?? 0);
                cmd.Parameters.AddWithValue("@deleted",
                    (short)Convert.ToInt16(pfProfile.Transform("RAW_COLLECT_SIG", "DELETED", 0) ?? (short)0));
                cmd.Parameters.AddWithValue("@isTraining", pfProfile.Default("IS_TRAINING") ?? 0);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.RollbackAsync(ct);
            rep.Ok.Add("INSERT 권한 확인 (시험 삽입 후 롤백)");
        }
        catch (Exception ex)
        {
            rep.Errors.Add("INSERT 권한 없음 또는 스키마 불일치: " + ex.Message);
        }
    }

    /// <summary>RAW_SIG_NAME 이 이미 있는 임무폴더를 센다.</summary>
    private static async Task CheckDuplicatesAsync(
        SqlConnection conn, List<CollectionRow> list, MigrationOptions opt, PreflightReport rep, CancellationToken ct)
    {
        var dup = new List<string>();
        foreach (var r in list)
        {
            ct.ThrowIfCancellationRequested();
            using var cmd = new SqlCommand(
                "SELECT COUNT(*) FROM RAW_COLLECT_SIG WHERE RAW_SIG_NAME = @n", conn);
            cmd.Parameters.AddWithValue("@n", Truncate(r.MissionName, 150));
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0) dup.Add(r.MissionName);
        }
        if (dup.Count > 0)
        {
            var head = string.Join(", ", dup.Take(3));
            var more = dup.Count > 3 ? $" 외 {dup.Count - 3}건" : "";
            if (opt.SkipDuplicates)
                rep.Warnings.Add($"이미 이관된 폴더 {dup.Count}건 — 건너뜁니다 ({head}{more})");
            else
                rep.Warnings.Add($"이미 이관된 폴더 {dup.Count}건 — 중복 삽입됩니다 ({head}{more})");
        }
        else rep.Ok.Add("중복 없음 — 모두 신규");
    }

    /// <summary>파일 점검: 보조정보 유무 · WAV 접근 · 크기.</summary>
    private static void CheckFiles(List<CollectionRow> list, MigrationOptions opt, PreflightReport rep)
    {
        long totalWav = 0;
        int oversize = 0, missing = 0, wavCount = 0;
        foreach (var r in list)
        {
            if (!r.HasSupplementAlg) rep.Warnings.Add($"{r.MissionName}: 보조정보.alg 없음 — SUPPLEMENT 생략");
            foreach (var w in r.WavFiles)
            {
                wavCount++;
                try
                {
                    var fi = new FileInfo(w);
                    if (!fi.Exists) { missing++; continue; }
                    totalWav += fi.Length;
                    if (opt.MaxWavBytes > 0 && fi.Length > opt.MaxWavBytes) oversize++;
                }
                catch { missing++; }
            }
        }
        rep.Ok.Add($"대상 {list.Count}개 폴더 · WAV {wavCount}개 · 총 {totalWav / 1024.0 / 1024:F1} MB");
        if (missing  > 0) rep.Errors.Add($"접근 불가 WAV {missing}개");
        if (oversize > 0) rep.Warnings.Add($"{opt.MaxWavBytes / 1024 / 1024}MB 초과 WAV {oversize}개 — 건너뜁니다");
    }

    public static async Task RunAsync(
        string connectionString,
        IEnumerable<CollectionRow> rows,
        IProgress<MigrationProgress>? progress,
        CancellationToken ct,
        MigrationOptions? options = null)
    {
        var opt = options ?? new MigrationOptions();

        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);

        // [찾기:세대] 261103 종합묶음 1~7 이 적용된 DB 인지 먼저 잰다.
        //   PROCESSING_STATE·ACCESS_LEVEL·DELETED 의 '정상' 값이 세대마다 다르므로
        //   리터럴 0 을 그대로 넣으면 신세대에서 CHECK 위반이거나 뜻이 달라진다.
        //   섞여 있으면 MixedSchemaGenerationException 으로 여기서 멈춘다.
        var profile = await TargetProfile.ProbeAsync(connectionString, null, ct);

        var list = rows.ToList();
        var prog = new MigrationProgress { TotalCollections = list.Count };

        for (int i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var row = list[i];

            prog.DoneCollections = i;
            prog.CurrentFolder = row.MissionName;
            prog.Phase = "시작";
            progress?.Report(prog);

            await MigrateRowAsync(conn, row, profile, opt, prog, progress, ct);
        }

        prog.DoneCollections = list.Count;
        prog.Phase = "완료";
        prog.CurrentFolder = "";
        progress?.Report(prog);
    }

    /// <summary>임무폴더 한 건을 자기 트랜잭션 안에서 이관하고 상태 · 오류 · 집계를 행에 남긴다.</summary>
    private static async Task MigrateRowAsync(
        SqlConnection conn, CollectionRow row, TargetProfile profile, MigrationOptions opt,
        MigrationProgress prog, IProgress<MigrationProgress>? progress, CancellationToken ct)
    {
        row.Status = "진행중";
        row.ErrorMessage = "";

        // 중복 건너뛰기
        if (opt.SkipDuplicates && await ExistsAsync(conn, row.MissionName, ct))
        {
            row.Status = "건너뜀";
            row.ErrorMessage = "이미 이관된 임무폴더 (RAW_SIG_NAME 중복)";
            return;
        }

        void Phase(string phase)
        {
            prog.Phase = phase;
            progress?.Report(prog);
        }

        using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
        try
        {
            // 0) 보조정보.alg 우선 파싱 → RAW_COLLECT_SIG의 RECORDING_DATETIME/SYSTEM/VESSEL에 사용
            AlgInfo? alg = null;
            if (row.HasSupplementAlg && row.SupplementAlgPath != null)
            {
                Phase("보조정보.alg 파싱");
                alg = AlgParser.TryParse(row.SupplementAlgPath);
            }

            // 1) RAW_COLLECT_SIG INSERT → RECORD_ID 획득
            Phase("RAW_COLLECT_SIG");
            int collectSigId = await InsertRawCollectSigAsync(conn, tx, row, alg, profile, ct);
            row.InsertedCollectSigId = collectSigId;

            // 2) RAW_COLLECT_SUPPLEMENT INSERT (보조정보.alg 있으면)
            int suppCount = 0;
            if (row.HasSupplementAlg && row.SupplementAlgPath != null)
            {
                Phase("RAW_COLLECT_SUPPLEMENT");
                suppCount = await InsertSupplementAsync(conn, tx, collectSigId, row.SupplementAlgPath, alg, profile, ct);
            }
            row.InsertedSupplementCount = suppCount;

            // 3) RAW_SCHANNEL_INFO INSERT (Signal_*.wav 각각)
            var (schCount, skipped) = await InsertChannelsAsync(conn, tx, row, collectSigId, profile, opt, Phase, ct);
            row.InsertedSchannelCount = schCount;

            await FinishRowAsync(tx, row, opt, suppCount, schCount, skipped, ct);
        }
        catch (OperationCanceledException)
        {
            try { await tx.RollbackAsync(ct); } catch { }
            row.Status = "취소";
            throw;
        }
        catch (Exception ex)
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { }
            row.Status = "실패";
            row.ErrorMessage = ex.Message;
        }
    }

    /// <summary>Signal_*.wav 마다 RAW_SCHANNEL_INFO 를 넣는다. 크기 초과 파일은 건너뛴다.</summary>
    /// <returns>넣은 채널 수와 건너뛴 WAV 수.</returns>
    private static async Task<(int Inserted, int Skipped)> InsertChannelsAsync(
        SqlConnection conn, SqlTransaction tx, CollectionRow row, int collectSigId, TargetProfile profile,
        MigrationOptions opt, Action<string> phase, CancellationToken ct)
    {
        int schCount = 0, skipped = 0;
        foreach (var wav in row.WavFiles)
        {
            ct.ThrowIfCancellationRequested();

            // FILESTREAM 컬럼에 전체 바이트를 올리므로 과대 파일은 메모리 보호를 위해 건너뛴다.
            if (IsOversize(wav, opt))
            {
                skipped++;
                continue;
            }

            phase($"RAW_SCHANNEL_INFO ({schCount + 1}/{row.WavCount})");
            await InsertSchannelInfoAsync(conn, tx, collectSigId, wav, profile, ct);
            schCount++;
        }
        return (schCount, skipped);
    }

    /// <summary>WAV 가 옵션의 최대 크기를 넘는지. 0(무제한)이거나 크기를 못 읽으면 false.</summary>
    private static bool IsOversize(string wav, MigrationOptions opt)
    {
        if (opt.MaxWavBytes <= 0) return false;
        long size = 0;
        try { size = new FileInfo(wav).Length; } catch { }
        return size > opt.MaxWavBytes;
    }

    /// <summary>DryRun 이면 롤백(시험완료), 아니면 커밋(완료)하고 행 상태를 남긴다.</summary>
    private static async Task FinishRowAsync(
        SqlTransaction tx, CollectionRow row, MigrationOptions opt, int suppCount, int schCount, int skipped,
        CancellationToken ct)
    {
        if (opt.DryRun)
        {
            await tx.RollbackAsync(ct);
            row.Status = "시험완료";
            row.ErrorMessage = $"DRY RUN — 검증만 수행, 롤백됨 (SIG 1, SUPP {suppCount}, SCH {schCount}"
                             + (skipped > 0 ? $", 크기초과 {skipped}건 제외" : "") + ")";
        }
        else
        {
            await tx.CommitAsync(ct);
            row.Status = "완료";
            if (skipped > 0)
                row.ErrorMessage = $"WAV {skipped}건은 크기 초과로 제외됨";
        }
    }
}
