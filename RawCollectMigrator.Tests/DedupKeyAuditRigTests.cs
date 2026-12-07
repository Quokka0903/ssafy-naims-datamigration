using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;
using Xunit.Abstractions;

namespace RawCollectMigrator.Tests;

// [찾기:리그감사]
/// <summary>
/// 리그 통합(<b>읽기 전용</b>) — 소스 Oracle 에서 dedup 키 고유성 검사(<see cref="DedupKeyAudit"/>)를 실제로 돌려 본다.
/// 이 검사는 승인 게이트 G2 의 근거인데 단위시험으로는 소스 DB 가 없어 돌 수 없다. 특히 PULSE_SEGMENTS 의
/// 「빈 이름 대체 키」(<see cref="BlankKeyFallback"/>) 가 실제 소스에서 4행·4조합으로 서로 구분되는지 본다.
/// 쓰기가 없다: 소스 SELECT 와 타겟 스키마 읽기뿐이다. <c>NAIMS_RIG=1</c> + <c>NAIMS_TEST_SRC_CONN</c> + <c>NAIMS_TEST_DST_CONN</c> 필요.
/// </summary>
public class DedupKeyAuditRigTests
{
    private readonly ITestOutputHelper _out;
    public DedupKeyAuditRigTests(ITestOutputHelper output) => _out = output;

    private static string? SrcConn => Environment.GetEnvironmentVariable("NAIMS_TEST_SRC_CONN");
    private static string? DstConn => Environment.GetEnvironmentVariable("NAIMS_TEST_DST_CONN");

    [SkippableFact]
    public async Task Rig_DedupKeyAudit_distinguishes_the_blank_name_pulse_segments()
    {
        Skip.IfNot(Environment.GetEnvironmentVariable("NAIMS_RIG") == "1", "NAIMS_RIG=1 필요(리그 opt-in)");
        Skip.If(string.IsNullOrEmpty(SrcConn) || string.IsNullOrEmpty(DstConn), "NAIMS_TEST_SRC_CONN / NAIMS_TEST_DST_CONN 필요");
        // 타겟은 스키마만 읽지만, 그래도 공용 DB 에 붙지 않게 쓰기 리그와 같은 이름 규칙을 따른다.
        Skip.If(DbToDbRigCommitTests.RefuseReason(DstConn) != null, "타겟이 시험용 로컬 DB 가 아님");

        var opt = new DbToDbOptions
        {
            SourceKind = DbProviderKind.Oracle,
            SourceMode = DbConnectionMode.Odbc,
            SourceConnStr = SrcConn!,
            TargetConnStr = DstConn!,
            Mode = RunMode.DryRun,
            UseDecryption = true,
        };
        var map = await MappingExporter.BuildSchemaMapAsync(opt, _ => { });
        var audits = await DedupKeyAudit.RunAsync(opt, map, _ => { });

        foreach (var a in audits.Where(a => a.SourceTable == "PULSE_SEGMENTS"))
            _out.WriteLine($"{a.SourceTable} [{a.Kind}] 대조 {a.Rows} · 고유조합 {a.Combos} · 제외 {a.Skipped} · {a.Verdict} · 열 {string.Join(",", a.Columns)}");

        var pulse = audits.Where(a => a.SourceTable == "PULSE_SEGMENTS").ToList();
        Assert.Equal(2, pulse.Count);                                        // 이름 있는 행 + 빈 이름 대체 키
        var fallback = Assert.Single(pulse, a => a.Kind.Contains("대체"));
        Assert.Equal(4, fallback.Rows);                                      // 소스 SEGMENT_ID 32~35
        Assert.Equal(4, fallback.Combos);                                    // 변경시각으로 서로 구분된다
        Assert.Equal(0, fallback.Collapse);
        var main = Assert.Single(pulse, a => !a.Kind.Contains("대체"));
        Assert.Equal(0, main.Skipped);                                       // 빈 이름 4행은 이제 대조에서 빠지지 않는다
        Assert.All(audits, a => Assert.True(a.Collapse == 0 && a.Error == null, $"{a.SourceTable}: {a.Verdict} {a.Error}"));
    }
}
