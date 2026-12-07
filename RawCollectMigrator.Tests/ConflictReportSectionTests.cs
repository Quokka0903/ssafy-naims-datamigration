using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 보고서의 「멱등 충돌」 요약. 복합키로 재사용한 행의 값이 소스와 다른지는 이관 정밀도의 유일한 사후 증거인데
/// 보고서 파일에 없었다. 요약은 표별 건수와 다른 컬럼만 적고 <b>값은 적지 않는다</b>(복호화한 이름 등 실명이 파일에 남지 않게).
/// </summary>
public sealed class ConflictReportSectionTests
{
    private static MigrationReport Report(params TableResult[] tables)
    {
        var r = new MigrationReport();
        r.Tables.AddRange(tables);
        return r;
    }

    private static ConflictRef Conflict(long srcPk, params (string Col, string Target, string Source)[] diffs)
    {
        var c = new ConflictRef { SourceTable = "CLASSES", TargetTable = "STD_CLASSES", SourcePk = srcPk, TargetRecordId = 1000 + srcPk };
        foreach (var d in diffs) c.Diffs.Add((d.Col, d.Target, d.Source));
        return c;
    }

    [Fact]
    public void No_conflicts_is_stated_explicitly_so_absence_is_distinguishable_from_a_missing_section()
    {
        var text = MigrationReportWriter.BuildConflictSection(Report(new TableResult { Source = "CLASSES", Target = "STD_CLASSES" }));

        Assert.StartsWith("[멱등 충돌] 없음", text);
        Assert.Contains("복합키", text);   // 무엇을 비교했는지(범위)를 함께 밝힌다
    }

    [Fact]
    public void Conflicts_are_summarised_per_table_with_row_counts_and_differing_columns_most_frequent_first()
    {
        var t = new TableResult { Source = "CLASSES", Target = "STD_CLASSES" };
        t.Conflicts.Add(Conflict(1, ("CLASS_NAME", "a", "b"), ("REMARKS", "x", "y")));
        t.Conflicts.Add(Conflict(2, ("CLASS_NAME", "c", "d")));
        t.Conflicts.Add(Conflict(3, ("CLASS_NAME", "e", "f")));

        var text = MigrationReportWriter.BuildConflictSection(Report(new TableResult { Source = "OTHER", Target = "STD_OTHER" }, t));

        Assert.Contains("[멱등 충돌 — 복합키로 재사용했는데 소스와 값이 다른 행]", text);
        Assert.Contains("CLASSES", text);
        Assert.Contains("3행", text);
        Assert.Contains("다른 컬럼: CLASS_NAME×3, REMARKS×1", text);   // 많은 컬럼 먼저
        Assert.Contains("합계 3행", text);
        Assert.DoesNotContain("OTHER", text);                          // 충돌 없는 표는 나오지 않는다
    }

    [Fact]
    public void Values_never_appear_in_the_report_text()
    {
        var t = new TableResult { Source = "VESSEL_DATA", Target = "STD_VESSEL_DATA" };
        t.Conflicts.Add(Conflict(7, ("VESSEL_NAME", "REAL-NAME-IN-TARGET", "REAL-NAME-FROM-SOURCE")));

        var text = MigrationReportWriter.BuildConflictSection(Report(t));

        Assert.Contains("VESSEL_NAME", text);                          // 컬럼 이름은 남긴다
        Assert.DoesNotContain("REAL-NAME", text);                      // 값은 어떤 쪽도 남기지 않는다
    }

    [Fact]
    public void Several_tables_are_listed_and_totalled()
    {
        var a = new TableResult { Source = "A", Target = "STD_A" }; a.Conflicts.Add(Conflict(1, ("X", "1", "2")));
        var b = new TableResult { Source = "B", Target = "STD_B" }; b.Conflicts.Add(Conflict(2, ("Y", "1", "2"))); b.Conflicts.Add(Conflict(3, ("Y", "3", "4")));

        var text = MigrationReportWriter.BuildConflictSection(Report(a, b));

        Assert.Contains("STD_A", text);
        Assert.Contains("STD_B", text);
        Assert.Contains("합계 3행", text);
    }
}
