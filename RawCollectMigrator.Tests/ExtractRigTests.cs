using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.ExtractRaw.Models;
using RawCollectMigrator.Features.ExtractRaw.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:발췌리그]
/// <summary>
/// 리그 — <b>발췌 원음 이관</b>(<see cref="ExtractMigrationExecutor"/>)을 NAIMS1 <b>실자료</b>로 돌린다.
/// 이벤트리스트.lst → PREC_SRC_SS_SIG_EVENT·SEGMENT 적재, 이관 루트 상태=미할당(1), 분석 결과 표 무적재,
/// DryRun 롤백, 재실행 멱등을 본다. 이 경로는 종전에 DB 리그가 없어 단위 시험(열 점검)만 있었다.
/// <para>
/// 켜는 법·차단 규칙은 <see cref="CollectionRigTests"/> 와 같다(NAIMS_RIG=1 · NAIMS_RIG_COMMIT=1 · NAIMS_TEST_DST_CONN,
/// localhost · NAIMS2_MigTest_*/MigVerify_*). 실자료(NAIMS1_REF_ROOT, 기본 D:\NAIMS1_Ref)가 없으면 건너뛴다.
/// 커밋 시험은 행을 남긴다 — 일회용 시험 DB 라 reset 이 지운다.
/// </para>
/// </summary>
public sealed class ExtractRigTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "naims_extrig_" + Guid.NewGuid().ToString("N"));

    public ExtractRigTests(ITestOutputHelper output) => _out = output;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* 임시 폴더 */ } }

    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");

    private static string RefRoot => Path.Combine(
        Environment.GetEnvironmentVariable("NAIMS1_REF_ROOT") ?? @"D:\NAIMS1_Ref", "D드라이브 루트에 복사", "USPASK_DATA");

    private static void RequireRig()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("NAIMS_RIG") == "1" &&
                   Environment.GetEnvironmentVariable("NAIMS_RIG_COMMIT") == "1", "NAIMS_RIG=1 과 NAIMS_RIG_COMMIT=1 필요");
        var refuse = DbToDbRigCommitTests.RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);
    }

    private static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>실자료 폴더를 임시 위치에 접두사를 붙여 복사한다(이름 중복 스킵과 섞이지 않게 + 이번 실행 행만 고르기 위해).</summary>
    private string Stage(string kindDir, string suffix, string prefix)
    {
        var src = Path.Combine(RefRoot, kindDir);
        Skip.IfNot(Directory.Exists(src), "NAIMS1 실자료 없음 — " + src);
        var root = Path.Combine(_root, kindDir);
        foreach (var d in Directory.GetDirectories(src, "*." + suffix))
            CopyDir(d, Path.Combine(root, prefix + Path.GetFileName(d)));
        Skip.If(!Directory.Exists(root), "실자료 폴더(*." + suffix + ") 없음");
        return root;
    }

    private static async Task<long> CountAsync(string table, string? where = null)
    {
        await using var cn = new SqlConnection(DstConn!);
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT_BIG(*) FROM [{table}]" + (where == null ? "" : " WHERE " + where);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static readonly string[] Tables =
    {
        "PREC_SRC_SIG", "PREC_SRC_COLLECT_SUPPLEMENT", "PREC_SRC_NB_SIG", "PREC_SRC_SS_SIG_EVENT",
        "PREC_SRC_SS_SIG_SEGMENT", "EXTRACT_DATA_STORE", "PREC_ANALYSIS",
    };

    private static async Task<long[]> TotalsAsync()
    {
        var r = new long[Tables.Length];
        for (int i = 0; i < Tables.Length; i++) r[i] = await CountAsync(Tables[i]);
        return r;
    }

    [SkippableFact]
    public async Task Rig_Extract_dryrun_leaves_nothing_behind()
    {
        RequireRig();
        var prefix = "RIGEXD_" + Guid.NewGuid().ToString("N")[..8] + "_";
        var items = ExtractScanner.ScanShortPeriod(Stage("단주기원음자료", "sd", prefix)).Where(i => i.IsSelected).ToList();
        Skip.If(items.Count == 0, "선택 가능한 단주기 항목 없음");

        var before = await TotalsAsync();
        await ExtractMigrationExecutor.RunAsync(DstConn!, items, null, CancellationToken.None, new ExtractOptions { DryRun = true });

        foreach (var i in items) _out.WriteLine($"{i.ItemName}: {i.MigStatus} {i.MigError}");
        Assert.All(items, i => Assert.Equal("시험완료", i.MigStatus));
        Assert.Equal(before, await TotalsAsync());
    }

    [SkippableFact]
    public async Task Rig_Extract_commit_loads_event_list_unassigned_and_rerun_inserts_nothing()
    {
        RequireRig();
        var prefix = "RIGEXC_" + Guid.NewGuid().ToString("N")[..8] + "_";
        var ss = ExtractScanner.ScanShortPeriod(Stage("단주기원음자료", "sd", prefix)).Where(i => i.IsSelected).ToList();
        var nb = ExtractScanner.ScanNarrowBand(Stage("협대역원음자료", "nb", prefix)).Where(i => i.IsSelected).ToList();
        Skip.If(ss.Count + nb.Count == 0, "선택 가능한 실자료 항목 없음");
        var items = ss.Concat(nb).ToList();

        var before = await TotalsAsync();
        await ExtractMigrationExecutor.RunAsync(DstConn!, items, null, CancellationToken.None, new ExtractOptions());
        foreach (var i in items)
            _out.WriteLine($"1회차 {i.ItemName}: {i.MigStatus} SIG={i.MigSigId} 보조={i.MigSupplementCount} 저장소={i.MigDataStoreCount} 상세={i.MigDetailCount} 이벤트원천={i.MigEventSource} {i.MigError}");
        Assert.All(items, i => Assert.Equal("완료", i.MigStatus));

        // 이벤트리스트.lst 가 있는 단주기 항목: 읽은 이벤트·세그먼트 수만큼 적재돼야 한다.
        foreach (var i in ss.Where(s => s.EventListPath != null && File.Exists(s.EventListPath)))
        {
            var (_, events, error) = EventListReader.Read(i.EventListPath!);
            Assert.Null(error);
            Assert.Equal(events.Count, await CountAsync("PREC_SRC_SS_SIG_EVENT", $"REF_PREC_SRC_SIG_ID = {i.MigSigId}"));
            Assert.Equal(events.Sum(e => e.Segments.Count), await CountAsync("PREC_SRC_SS_SIG_SEGMENT",
                $"REF_PREC_SRC_SS_SIG_EVENT_ID IN (SELECT RECORD_ID FROM PREC_SRC_SS_SIG_EVENT WHERE REF_PREC_SRC_SIG_ID = {i.MigSigId})"));
        }

        // 이관 루트는 미할당(1)·레거시 표시이고, 분석 결과 표는 한 행도 늘지 않는다.
        var like = $"PREC_SRC_SIG_NAME LIKE '{prefix}%'";
        Assert.Equal(items.Count, await CountAsync("PREC_SRC_SIG", like));
        Assert.Equal(items.Count, await CountAsync("PREC_SRC_SIG", like + " AND OPERATION_STATE = 1 AND IS_LEGACY = 1"));
        var after = await TotalsAsync();
        Assert.Equal(before[^1], after[^1]);   // PREC_ANALYSIS

        // 재실행 — 새로 스캔해 다시 돌려도 한 행도 더 넣지 않는다.
        var again = ExtractScanner.ScanShortPeriod(Path.Combine(_root, "단주기원음자료")).Concat(
                    ExtractScanner.ScanNarrowBand(Path.Combine(_root, "협대역원음자료"))).Where(i => i.IsSelected).ToList();
        await ExtractMigrationExecutor.RunAsync(DstConn!, again, null, CancellationToken.None, new ExtractOptions());
        Assert.All(again, i => Assert.Equal("건너뜀", i.MigStatus));
        Assert.Equal(after, await TotalsAsync());
    }
}
