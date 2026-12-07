using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 중단(예외·취소)된 실행의 보고서. 종전에는 파일이 없어 밤샘 실행이 중간에 죽으면 사유를 화면 로그 밖에서 찾을 수 없었다.
/// 단일 트랜잭션이라 중단이면 DB 에 반영된 것이 없다 — 보고서가 그것을 분명히 말해야 하고,
/// 롤백된 행의 소스PK→RECORD_ID 매핑은 실제 DB 와 맞지 않으므로 적지 않는다.
/// </summary>
public sealed class AbortReportTests
{
    private const string Secret = "SecretPw!9";

    private static (string Normal, string Abort) Write()
    {
        var opt = new DbToDbOptions { SourceConnStr = $"DSN=naims;UID=system;PWD={Secret}", TargetConnStr = $"Server=localhost;Database=NAIMS2_MigTest_X;User Id=u;Password={Secret};" };
        var ids = new IdRemapper();
        ids.Add("CLASSES", 7, 1007);
        var report = new MigrationReport();
        report.Tables.Add(new TableResult { Source = "CLASSES", Target = "STD_CLASSES" });
        var w = new MigrationReportWriter(opt, new CryptoContext(), ids);
        var tag = Guid.NewGuid().ToString("N");
        var normal = File.ReadAllText(w.WriteReportFile(report, "Commit(실제 적재)", "t_n_" + tag));
        var abort = File.ReadAllText(w.WriteReportFile(report, "Commit(실제 적재) — 중단", "t_a_" + tag, "사용자 취소"));
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "logs"), $"dbtodb_report_t_?_{tag}.txt")) File.Delete(f);
        return (normal, abort);
    }

    [Fact]
    public void Abort_report_says_nothing_was_applied_and_gives_the_reason()
    {
        var (_, abort) = Write();
        Assert.Contains("[중단]", abort);
        Assert.Contains("롤백", abort);
        Assert.Contains("사유 : 사용자 취소", abort);
    }

    [Fact]
    public void Abort_report_omits_the_id_mapping_but_a_normal_report_keeps_it()
    {
        var (normal, abort) = Write();
        Assert.Contains("[소스 PK → 타겟 RECORD_ID 매핑]", normal);
        Assert.DoesNotContain("[중단]", normal);
        Assert.DoesNotContain("[소스 PK → 타겟 RECORD_ID 매핑]", abort);
        Assert.DoesNotContain("1007", abort);
    }

    [Fact]
    public void A_status_override_replaces_the_rollback_claim_when_the_commit_outcome_is_not_certain()
    {
        var opt = new DbToDbOptions { SourceConnStr = "DSN=naims", TargetConnStr = "Server=localhost;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;" };
        var w = new MigrationReportWriter(opt, new CryptoContext(), new IdRemapper());
        var tag = Guid.NewGuid().ToString("N");
        var path = w.WriteReportFile(new MigrationReport(), "Commit — 중단", "t_s_" + tag, "연결 끊김", "커밋 도중 중단됐다 — 커밋됐는지 확인되지 않는다.");
        try
        {
            var text = File.ReadAllText(path);
            Assert.Contains("커밋됐는지 확인되지 않는다", text);
            Assert.DoesNotContain("롤백했으므로", text);
            Assert.Contains("사유 : 연결 끊김", text);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Abort_reason_text_is_masked_when_the_driver_echoes_a_connection_string()
    {
        var text = SecretStore.MaskInText($"[OdbcException] ERROR [08001] DSN=naims;UID=system;PWD={Secret}; 연결 실패");
        Assert.DoesNotContain(Secret, text);
        Assert.Contains("연결 실패", text);
    }

    [Fact]
    public void Neither_report_leaks_the_password()
    {
        var (normal, abort) = Write();
        Assert.DoesNotContain(Secret, normal);
        Assert.DoesNotContain(Secret, abort);
    }
}
