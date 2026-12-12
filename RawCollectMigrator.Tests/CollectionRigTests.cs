using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.Collection.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:수집리그]
/// <summary>
/// 리그 — <b>수집 원음 이관</b>(<see cref="MigrationExecutor"/>)의 ① 시험 실행(DryRun)이 아무것도 남기지 않는지
/// ② 커밋한 입력을 다시 돌리면 아무것도 더 넣지 않는지(멱등) ③ 실제로 저장된 WAV 바이트가 파일과 같은지.
/// 입력은 임시 폴더에 만든 <b>합성 임무 폴더</b>(협대역/Signal_*.wav · 보조정보.alg)라 NAS·실자료가 필요 없다.
/// <para>
/// 켜는 법·차단 규칙은 <see cref="DbToDbRigCommitTests"/> 와 같다:
/// <c>NAIMS_RIG=1</c> + <c>NAIMS_RIG_COMMIT=1</c> + <c>NAIMS_TEST_DST_CONN</c>(localhost · NAIMS2_MigTest_*/MigVerify_*).
/// 커밋 시험은 합성 폴더의 행을 타겟에 남긴다 — 일회용 시험 DB 라 야간 되돌림(reset)이 지운다. 직접 DELETE 하지 않는다.
/// </para>
/// </summary>
public sealed class CollectionRigTests : IDisposable
{
    private readonly ITestOutputHelper _out;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "naims_collrig_" + Guid.NewGuid().ToString("N"));

    public CollectionRigTests(ITestOutputHelper output) => _out = output;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* 임시 폴더 */ } }

    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");

    private static void RequireRig()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("NAIMS_RIG") == "1" &&
                   Environment.GetEnvironmentVariable("NAIMS_RIG_COMMIT") == "1", "NAIMS_RIG=1 과 NAIMS_RIG_COMMIT=1 필요");
        var refuse = DbToDbRigCommitTests.RefuseReason(DstConn);
        Skip.If(refuse != null, "쓰기 차단 — " + refuse);
    }

    /// <summary>헤더가 올바른 최소 PCM WAV(16-bit 모노). 본문 길이는 <paramref name="samples"/> 로 정한다.</summary>
    private static byte[] MakeWav(int samples, int sampleRate = 8000)
    {
        int dataBytes = samples * 2;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + dataBytes); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(dataBytes);
        for (int i = 0; i < samples; i++) w.Write((short)(i % 200 - 100));
        return ms.ToArray();
    }

    /// <summary>합성 임무 폴더를 만든다. 이름 접두사로 이번 실행의 행만 골라낼 수 있다.</summary>
    private string Mission(string prefix, string name, int wavCount, bool alg)
    {
        var dir = Path.Combine(_root, prefix + name);
        Directory.CreateDirectory(dir);
        if (alg) File.WriteAllBytes(Path.Combine(dir, "보조정보.alg"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        if (wavCount > 0)
        {
            var nb = Path.Combine(dir, "협대역");
            Directory.CreateDirectory(nb);
            for (int i = 1; i <= wavCount; i++)
                File.WriteAllBytes(Path.Combine(nb, $"Signal_{i:000}.wav"), MakeWav(400 * i));
        }
        return dir;
    }

    private static async Task<long> CountAsync(string conn, string table, string? where = null)
    {
        await using var cn = new SqlConnection(conn);
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT_BIG(*) FROM [{table}]" + (where == null ? "" : " WHERE " + where);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<long> StoredWavBytesAsync(string conn, string prefix)
    {
        await using var cn = new SqlConnection(conn);
        await cn.OpenAsync();
        await using var cmd = cn.CreateCommand();
        cmd.CommandText =
            "SELECT ISNULL(SUM(CAST(DATALENGTH(s.CHANNEL_AUDIO_FILE) AS bigint)), 0) FROM RAW_SCHANNEL_INFO s " +
            "JOIN RAW_COLLECT_SIG g ON g.RECORD_ID = s.REF_RAW_COLLECT_SIG_ID WHERE g.RAW_SIG_NAME LIKE @p";
        cmd.Parameters.AddWithValue("@p", prefix + "%");
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static async Task<(long Sig, long Supp, long Sch)> TotalsAsync(string conn) =>
        (await CountAsync(conn, "RAW_COLLECT_SIG"),
         await CountAsync(conn, "RAW_COLLECT_SUPPLEMENT"),
         await CountAsync(conn, "RAW_SCHANNEL_INFO"));

    [SkippableFact]
    public async Task Rig_Collection_dryrun_leaves_nothing_behind()
    {
        RequireRig();
        var prefix = "RIGDRY_" + Guid.NewGuid().ToString("N")[..8] + "_";
        Mission(prefix, "A", wavCount: 2, alg: true);
        Mission(prefix, "B", wavCount: 1, alg: false);

        var before = await TotalsAsync(DstConn!);
        var rows = CollectionScanner.Scan(_root).Where(r => r.IsSelected).ToList();
        Assert.Equal(2, rows.Count);

        await MigrationExecutor.RunAsync(DstConn!, rows, null, CancellationToken.None, new MigrationOptions { DryRun = true });

        foreach (var r in rows) _out.WriteLine($"{r.MissionName}: {r.Status} — {r.ErrorMessage}");
        Assert.All(rows, r => Assert.Equal("시험완료", r.Status));
        Assert.Equal(before, await TotalsAsync(DstConn!));   // 롤백 — 한 행도 남지 않는다
        Assert.Equal(0, await CountAsync(DstConn!, "RAW_COLLECT_SIG", $"RAW_SIG_NAME LIKE '{prefix}%'"));
    }

    [SkippableFact]
    public async Task Rig_Collection_commit_then_rerun_inserts_nothing()
    {
        RequireRig();
        var prefix = "RIGCOMMIT_" + Guid.NewGuid().ToString("N")[..8] + "_";
        var a = Mission(prefix, "A", wavCount: 2, alg: true);    // SIG 1 + SUPP 1 + SCH 2
        var b = Mission(prefix, "B", wavCount: 1, alg: false);   // SIG 1 + SCH 1 (보조정보 없음 → SUPP 생략)
        Mission(prefix, "C", wavCount: 0, alg: true);            // WAV 없음 → 대상 없음(선택되지 않는다)

        long expectedWavBytes = Directory.GetFiles(a, "Signal_*.wav", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
                              + Directory.GetFiles(b, "Signal_*.wav", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

        var before = await TotalsAsync(DstConn!);

        // ── 1회차: 커밋 ──
        var first = CollectionScanner.Scan(_root).Where(r => r.IsSelected).ToList();
        Assert.Equal(2, first.Count);   // C 는 WAV 가 없어 스스로 빠진다
        await MigrationExecutor.RunAsync(DstConn!, first, null, CancellationToken.None, new MigrationOptions());
        foreach (var r in first) _out.WriteLine($"1회차 {r.MissionName}: {r.Status} SIG={r.InsertedCollectSigId} SUPP={r.InsertedSupplementCount} SCH={r.InsertedSchannelCount} {r.ErrorMessage}");
        Assert.All(first, r => Assert.Equal("완료", r.Status));

        var afterFirst = await TotalsAsync(DstConn!);
        _out.WriteLine($"행 합계 SIG/SUPP/SCH: {before} → {afterFirst}");
        Assert.Equal(before.Sig + 2, afterFirst.Sig);
        Assert.Equal(before.Supp + 1, afterFirst.Supp);
        Assert.Equal(before.Sch + 3, afterFirst.Sch);

        // 저장된 WAV 가 파일과 같은 크기만큼 들어갔는가 — 행 수만 맞고 내용이 비는 것을 잡는다.
        Assert.Equal(expectedWavBytes, await StoredWavBytesAsync(DstConn!, prefix));

        // ── 2회차: 같은 입력을 새로 스캔해 다시 돌린다 ──
        var second = CollectionScanner.Scan(_root).Where(r => r.IsSelected).ToList();
        await MigrationExecutor.RunAsync(DstConn!, second, null, CancellationToken.None, new MigrationOptions());
        foreach (var r in second) _out.WriteLine($"2회차 {r.MissionName}: {r.Status} {r.ErrorMessage}");
        Assert.All(second, r => Assert.Equal("건너뜀", r.Status));
        Assert.Equal(afterFirst, await TotalsAsync(DstConn!));   // 멱등 — 한 행도 더 넣지 않는다
    }
}
