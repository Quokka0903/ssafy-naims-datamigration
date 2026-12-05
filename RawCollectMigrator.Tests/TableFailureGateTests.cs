using System.Linq;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 승인 게이트(G4 「코드·매핑 결함」)가 무엇을 차단하는가. 특히 <b>테이블 전체가 이관되지 못한 경우</b>:
/// 예전에는 그 사실이 TableResult.Errors 표본 한 줄로만 남고 사유 분류가 없어 게이트를 통과했다 —
/// 표 하나가 통째로 빠진 채 커밋 승인이 가능했다. 자료 문제(참조 파일 부재 등)는 사람이 판단할 경고라 차단하지 않는다.
/// </summary>
public sealed class TableFailureGateTests
{
    private static MigrationReport Report(params TableResult[] tables)
    {
        var r = new MigrationReport();
        r.Tables.AddRange(tables);
        return r;
    }

    private static TableResult Table(string name, int sourceRows = 10) => new() { Source = name, Target = "STD_" + name, SourceRows = sourceRows };

    private static GateScore DefectGate(MigrationReport r)
    {
        var g = new GateScore { Name = "test" };
        MigrationSession.AddG4DefectChecks(g, r);
        return g;
    }

    [Fact]
    public void RecordTableFailure_keeps_the_message_and_adds_the_gate_category_without_raising_the_skip_rate()
    {
        var t = Table("SIGNATURES");

        t.RecordTableFailure("소스 읽기 실패: 연결이 끊겼습니다");

        Assert.Single(t.Errors);
        Assert.Equal("소스 읽기 실패: 연결이 끊겼습니다", t.Errors[0]);
        Assert.Equal(1, t.SkipReasons[SkipKind.TableFailed]);
        Assert.Equal(0, t.Skipped);   // 행 스킵이 아니다 — 스킵률(%)을 부풀리지 않는다
        Assert.Contains("오류 1", t.Summary);
        Assert.Contains(SkipKind.TableFailed, t.Summary);
    }

    [Fact]
    public void A_table_that_failed_as_a_whole_blocks_approval()
    {
        var failed = Table("HARMONICS", sourceRows: 0);
        failed.RecordTableFailure("플랜 오류: 소스 PK 컬럼 'HARM_ID' 가 HARMONICS 에 없음");
        var report = Report(Table("CLASSES"), failed);

        var gate = DefectGate(report);

        Assert.False(gate.Pass);
        Assert.Equal(1, MigrationSession.CountCodeDefects(report));
        Assert.Contains(gate.Checks, c => c.Name == "코드·매핑 결함" && !c.Pass && c.Blocking);
    }

    [Fact]
    public void A_report_without_defects_passes_even_with_informational_error_samples()
    {
        var t = Table("PULSES");
        t.Errors.Add("부모 ... 타겟 자식 3건 / 소스 4건 — 부분 누락 의심");   // 표본일 뿐 — 사유 분류 없음

        Assert.True(DefectGate(Report(Table("CLASSES"), t)).Pass);
        Assert.Equal(0, MigrationSession.CountCodeDefects(Report(t)));
    }

    [Theory]
    [InlineData(SkipKind.TypeCast)]
    [InlineData(SkipKind.FkUndeclared)]
    [InlineData(SkipKind.NoRule)]
    [InlineData(SkipKind.RuleNotImplemented)]
    [InlineData(SkipKind.Exception)]
    [InlineData(SkipKind.TableFailed)]
    public void Tool_defects_block(string kind)
    {
        var t = Table("X");
        t.AddSkipReason(kind);

        Assert.Equal(1, MigrationSession.CountCodeDefects(Report(t)));
        Assert.False(DefectGate(Report(t)).Pass);
    }

    [Theory]
    [InlineData(SkipKind.MissingFile)]        // 자료를 구해 오거나 빈 채로 갈지 사람이 정한다
    [InlineData(SkipKind.FkParentMissing)]
    [InlineData(SkipKind.FkZeroSentinel)]
    [InlineData(SkipKind.NotNull)]
    [InlineData(SkipKind.ManualDiscard)]      // 사고가 아니라 결정이다
    public void Data_problems_and_user_decisions_do_not_count_as_tool_defects(string kind)
    {
        var t = Table("X");
        t.AddSkipReason(kind);

        Assert.Equal(0, MigrationSession.CountCodeDefects(Report(t)));
        Assert.True(DefectGate(Report(t)).Pass);
    }

    [Fact]
    public void Defects_are_summed_across_tables()
    {
        var a = Table("A"); a.AddSkipReason(SkipKind.TypeCast); a.AddSkipReason(SkipKind.TypeCast);
        var b = Table("B"); b.RecordTableFailure("x");

        Assert.Equal(3, MigrationSession.CountCodeDefects(Report(a, Table("C"), b)));
    }
}
