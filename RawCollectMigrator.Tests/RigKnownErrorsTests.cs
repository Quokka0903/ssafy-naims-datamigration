using RawCollectMigrator.Features.DbToDb.Models;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>리그의 「알려진 오류 외 새 오류 0」 판정(D2)이 알려진 것만 통과시키고 새 것은 잡는지 — 리그 없이 확인한다.</summary>
public sealed class RigKnownErrorsTests
{
    private static TableResult Table(string target, int errors, string? reason = null)
    {
        var t = new TableResult { Source = "S", Target = target };
        for (int i = 0; i < errors; i++) t.Errors.Add("e" + i);
        if (reason != null) t.SkipReasons[reason] = errors;
        return t;
    }

    private static MigrationReport Report(params TableResult[] tables)
    {
        var r = new MigrationReport();
        r.Tables.AddRange(tables);
        return r;
    }

    [Fact]
    public void The_baselines_known_errors_pass()
    {
        Assert.Empty(DbToDbRigTests.UnexpectedErrors(Report(
            Table("STD_CHARACTERISTICS", 8, "FK-센티넬없음"),
            Table("STD_TR_FRAME_SNIPPET_LINK", 5, "FK-부모미이관"),
            Table("STD_CLASSES", 0))));
    }

    [Fact]
    public void An_error_in_another_table_is_new()
        => Assert.Single(DbToDbRigTests.UnexpectedErrors(Report(Table("STD_VESSEL_DATA", 1, "타입변환"))));

    [Fact]
    public void More_errors_than_the_known_maximum_are_new()
        => Assert.Single(DbToDbRigTests.UnexpectedErrors(Report(Table("STD_CHARACTERISTICS", 9, "FK-센티넬없음"))));

    [Fact]
    public void A_new_reason_in_a_known_table_is_new()
        => Assert.Single(DbToDbRigTests.UnexpectedErrors(Report(Table("STD_CHARACTERISTICS", 3, "타입변환"))));
}
