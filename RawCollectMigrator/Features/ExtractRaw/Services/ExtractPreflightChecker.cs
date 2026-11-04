using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.ExtractRaw.Services.ExtractRowInserter;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>
/// 발췌 원음 이관 사전 점검(<see cref="ExtractMigrationExecutor"/> 에서 분리).
/// DB 연결 · 대상 테이블 건수 · 타겟 세대 · 쓰기 권한(시험 삽입 후 롤백) · 중복, 그리고 파일 상태를 본다.
/// </summary>
public static class ExtractPreflightChecker
{
    // ── 사전 점검 ────────────────────────────────────────────────

    /// <summary>
    /// 실제 이관 전 안전 점검을 수행한다(읽기 위주, DB 상태를 바꾸지 않음).
    /// 점검 항목: DB 연결·대상 6개 테이블 건수 조회, 시험 INSERT 후 롤백으로 쓰기 권한 확인,
    /// PREC_SRC_SIG_NAME 중복 조회, WAV 존재/크기·보조정보(alg)·SPS/이벤트 리스트 유무.
    /// 시험 삽입은 트랜잭션 롤백으로 되돌리므로 영구 반영은 없다.
    /// </summary>
    /// <param name="connStr">타겟 MsSQL 연결 문자열.</param>
    /// <param name="items">점검할 발췌 원음 항목들.</param>
    /// <param name="opt">중복 스킵·최대 WAV 크기 등 실행 옵션(경고 문구 판정에 사용).</param>
    /// <param name="ct">비동기 취소 토큰.</param>
    /// <returns>Ok/Warnings/Errors 와 진행 가능 여부(CanProceed = 오류 0건)를 담은 리포트.</returns>
    public static async Task<ExtractPreflight> CheckAsync(
        string connStr, IEnumerable<ExtractItem> items, ExtractOptions opt, CancellationToken ct = default)
    {
        var rep = new ExtractPreflight();
        var list = items.ToList();

        try
        {
            // 세대가 섞인 DB 면 파일 점검까지 가지 않고 바로 돌려준다(진행 불가).
            if (!await CheckDatabaseAsync(connStr, list, opt, rep, ct)) return rep;
        }
        catch (Exception ex)
        {
            rep.Errors.Add("DB 점검 실패:\n  " + ExceptionText.Describe(ex));
        }

        CheckFiles(list, opt, rep);
        rep.CanProceed = rep.Errors.Count == 0;
        return rep;
    }

    /// <summary>DB 연결 · 대상 테이블 건수 · 타겟 세대 · 쓰기 권한 · 중복을 차례로 본다.</summary>
    /// <returns>타겟 세대가 섞여 있어 더 볼 수 없으면 false.</returns>
    private static async Task<bool> CheckDatabaseAsync(
        string connStr, List<ExtractItem> list, ExtractOptions opt, ExtractPreflight rep, CancellationToken ct)
    {
        await using var conn = new SqlConnection(connStr);
        await conn.OpenAsync(ct);
        rep.Ok.Add($"DB 연결 성공 ({conn.DataSource} / {conn.Database})");

        foreach (var t in new[]
        {
            "PREC_SRC_SIG", "PREC_SRC_COLLECT_SUPPLEMENT", "EXTRACT_DATA_STORE",
            "PREC_SRC_NB_SIG", "PREC_SRC_SS_SIG_EVENT", "PREC_SRC_SS_SIG_SEGMENT"
        })
        {
            using var cmd = new SqlCommand($"SELECT COUNT_BIG(*) FROM [{t}]", conn);
            var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            rep.Ok.Add($"{t} — 현재 {n:N0}건");
        }

        // [찾기:세대] 타겟 세대 실측. 발췌 트랙은 개명된 열을 쓰므로 이름부터 갈린다.
        TargetProfile pfProfile;
        try
        {
            pfProfile = await TargetProfile.ProbeAsync(connStr, null, ct);
            rep.Ok.Add($"타겟 스키마 세대: {pfProfile.Generation} " +
                       (pfProfile.Generation == SchemaGeneration.Final1
                        ? "(261103 종합묶음 1~7 적용됨)" : "(묶음 미적용 — 구세대)"));
        }
        catch (MixedSchemaGenerationException ex)
        {
            rep.Errors.Add(ex.Message);
            return false;
        }

        await CheckInsertPermissionAsync(conn, pfProfile, rep, ct);
        await CheckDuplicatesAsync(conn, list, opt, rep, ct);
        return true;
    }

    /// <summary>쓰기 권한 확인: 시험 삽입 후 롤백.</summary>
    private static async Task CheckInsertPermissionAsync(
        SqlConnection conn, TargetProfile pfProfile, ExtractPreflight rep, CancellationToken ct)
    {
        try
        {
            using var tx = (SqlTransaction)await conn.BeginTransactionAsync(ct);
            // [찾기:세대] 묶음 5 A 로 PREC_SRC_SIG.PROCESSING_STATE 가 OPERATION_STATE 로 개명됐다.
            //   컬럼명을 박아 두면 신세대 DB 에서 이 시험 삽입이 '잘못된 열 이름' 으로 실패하고,
            //   사전점검은 그것을 "INSERT 권한 없음" 으로 오보한다. 세대에서 이름을 받아 쓴다.
            string stateCol = pfProfile.ResolveColumn("PREC_SRC_SIG", "PROCESSING_STATE");
            using (var cmd = new SqlCommand(
                "INSERT INTO PREC_SRC_SIG (REF_EXT_SIG_ID,PREC_SRC_SIG_NAME,PREC_SRC_SIG_TYPE,SAMPLING_RATE," +
                $"EXTRACT_DATETIME,EXTRACT_OPERATOR,{stateCol},CHNG_DATETIME,DELETED,IS_TRAINING," +
                "ACCESS_LEVEL,IS_LEGACY) " +
                "VALUES (-1,'__preflight__',@type,0,SYSDATETIME(),'MIGRATION',@state,SYSDATETIME()," +
                "@deleted,@isTraining,@accLvl,1)", conn, tx))
            {
                cmd.Parameters.AddWithValue("@type",
                    pfProfile.Transform("PREC_SRC_SIG", "PREC_SRC_SIG_TYPE", 0) ?? 0);
                cmd.Parameters.AddWithValue("@state",
                    pfProfile.Transform("PREC_SRC_SIG", stateCol, 0) ?? 0);
                cmd.Parameters.AddWithValue("@deleted",
                    (short)Convert.ToInt16(pfProfile.Transform("PREC_SRC_SIG", "DELETED", 0) ?? (short)0));
                cmd.Parameters.AddWithValue("@isTraining", pfProfile.Default("IS_TRAINING") ?? 0);
                cmd.Parameters.AddWithValue("@accLvl",
                    pfProfile.Transform("PREC_SRC_SIG", "ACCESS_LEVEL", 0) ?? 0);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            await tx.RollbackAsync(ct);
            rep.Ok.Add("INSERT 권한 확인 (시험 삽입 후 롤백)");
        }
        catch (Exception ex)
        {
            rep.Errors.Add("INSERT 권한 없음 또는 스키마 불일치:\n  " + ExceptionText.Describe(ex));
        }
    }

    /// <summary>PREC_SRC_SIG_NAME 이 이미 있는 항목을 센다.</summary>
    private static async Task CheckDuplicatesAsync(
        SqlConnection conn, List<ExtractItem> list, ExtractOptions opt, ExtractPreflight rep, CancellationToken ct)
    {
        var dup = new List<string>();
        foreach (var it in list)
        {
            ct.ThrowIfCancellationRequested();
            using var cmd = new SqlCommand(
                "SELECT COUNT(*) FROM PREC_SRC_SIG WHERE PREC_SRC_SIG_NAME = @n", conn);
            cmd.Parameters.AddWithValue("@n", Trunc(it.ItemName, 150));
            if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0) dup.Add(it.ItemName);
        }
        if (dup.Count > 0)
        {
            var head = string.Join(", ", dup.Take(3));
            var more = dup.Count > 3 ? $" 외 {dup.Count - 3}건" : "";
            rep.Warnings.Add(opt.SkipDuplicates
                ? $"이미 이관된 항목 {dup.Count}건 — 건너뜁니다 ({head}{more})"
                : $"이미 이관된 항목 {dup.Count}건 — 중복 삽입됩니다 ({head}{more})");
        }
        else rep.Ok.Add("중복 없음 — 모두 신규");
    }

    /// <summary>파일 점검: WAV 존재 · 크기, 보조정보 · DMF · 수집체계 식별, 단주기 인덱스 파일.</summary>
    private static void CheckFiles(List<ExtractItem> list, ExtractOptions opt, ExtractPreflight rep)
    {
        var tally = new FileTally();
        foreach (var it in list)
        {
            TallyMetadata(it, tally);
            TallyWavs(it, opt, tally);
        }
        ReportFileTally(list.Count, opt, tally, rep);
    }

    /// <summary>보조정보 · DMF · 수집체계 · 단주기 인덱스 유무를 센다.</summary>
    private static void TallyMetadata(ExtractItem it, FileTally tally)
    {
        if (!it.HasAlg) tally.NoAlg++;

        // [NAIMS-ISSUE:DMF-METADATA] DMF 는 없어도 되지만, 있는데 못 쓰면 반드시 드러나야 한다.
        if (!it.HasDmf) tally.NoDmf++;
        else
        {
            if (!RecordingSystem.IsIdentified(it.Dmf!.RecordingSystem)) tally.DmfNoSystem++;
            foreach (var u in it.Dmf!.PendingKeys())
                if (!tally.DmfUnmapped.Contains(u)) tally.DmfUnmapped.Add(u);
        }
        // 두 출처 모두로 수집체계를 못 정하면 ETC 로 들어간다 — 미리 알려 준다.
        var algCls = it.HasAlg && it.AlgPath != null ? AlgParser.TryParse(it.AlgPath)?.DetVesselClass : null;
        if (!(it.HasDmf && RecordingSystem.IsIdentified(it.Dmf!.RecordingSystem))
            && !RecordingSystem.IsIdentified(algCls)) tally.SystemUnknown++;
        if (it.Kind == ExtractKind.ShortPeriod && !it.HasSpsList && !it.HasEventList) tally.NoIndex++;
    }

    /// <summary>WAV 개수 · 총 크기 · 접근 불가 · 크기 초과를 센다.</summary>
    private static void TallyWavs(ExtractItem it, ExtractOptions opt, FileTally tally)
    {
        foreach (var w in it.WavPaths)
        {
            tally.Wavs++;
            try
            {
                var fi = new FileInfo(w);
                if (!fi.Exists) { tally.Missing++; continue; }
                tally.TotalBytes += fi.Length;
                if (opt.MaxWavBytes > 0 && fi.Length > opt.MaxWavBytes) tally.Oversize++;
            }
            catch { tally.Missing++; }
        }
    }

    /// <summary>센 결과를 점검 보고서 문구로 옮긴다.</summary>
    private static void ReportFileTally(int itemCount, ExtractOptions opt, FileTally tally, ExtractPreflight rep)
    {
        rep.Ok.Add($"대상 {itemCount}건 · WAV {tally.Wavs}개 · {tally.TotalBytes / 1024.0 / 1024:F1} MB");
        if (tally.Missing  > 0) rep.Errors.Add($"접근 불가 WAV {tally.Missing}개");
        if (tally.Oversize > 0) rep.Warnings.Add($"{opt.MaxWavBytes / 1024 / 1024}MB 초과 WAV {tally.Oversize}개 — 제외됩니다");
        if (tally.NoAlg    > 0) rep.Warnings.Add($"보조정보.alg 없는 항목 {tally.NoAlg}건 — SUPPLEMENT 생략");
        rep.Ok.Add(tally.NoDmf == 0
            ? $"자료관리파일.DMF {itemCount}건 모두 확인 — RECORDING_* 를 DMF 로 채웁니다"
            : $"자료관리파일.DMF 없는 항목 {tally.NoDmf}건 — 해당 항목은 .alg/폴더명으로 채웁니다(정상)");
        if (tally.DmfNoSystem > 0)
            rep.Warnings.Add($"DMF 는 있으나 [LIST]수집체계 를 식별할 수 없는 항목 {tally.DmfNoSystem}건 — .alg 로 대체합니다");
        if (tally.SystemUnknown > 0)
            rep.Warnings.Add($"수집체계를 어느 출처로도 정할 수 없는 항목 {tally.SystemUnknown}건 — RECORDING_SYSTEM 이 ETC 로 들어갑니다");
        if (tally.DmfUnmapped.Count > 0)
        {
            var head = string.Join(", ", tally.DmfUnmapped.Take(6));
            var more = tally.DmfUnmapped.Count > 6 ? $" 외 {tally.DmfUnmapped.Count - 6}종" : "";
            rep.Warnings.Add($"DMF 에 값이 있으나 이관 대상 컬럼이 정해지지 않은 키 {tally.DmfUnmapped.Count}종 — 이번 이관에서 DB 에 들어가지 않습니다 ({head}{more})");
        }
        if (tally.NoIndex > 0) rep.Warnings.Add($"SPSlist·이벤트리스트 둘 다 없는 단주기 {tally.NoIndex}건 — 이벤트/세그먼트 생략");
    }

    /// <summary>파일 점검 집계.</summary>
    private sealed class FileTally
    {
        public long TotalBytes { get; set; }
        public int Wavs { get; set; }
        public int Missing { get; set; }
        public int Oversize { get; set; }
        public int NoAlg { get; set; }
        public int NoIndex { get; set; }
        public int NoDmf { get; set; }
        public int DmfNoSystem { get; set; }
        public int SystemUnknown { get; set; }
        public List<string> DmfUnmapped { get; } = new();
    }
}
