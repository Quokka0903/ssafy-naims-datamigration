using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 사후 검증을 「이번 이관이 새로 넣은 행」으로 한정하는 질의 조각. 실측 근거: 이관은 스니펫·링크 15행만 넣었는데
/// 표 전체를 훑은 검증이 이관 전부터 있던 행의 고아 FK·빈 이름을 「문제 5건」으로 띄웠다.
/// </summary>
public sealed class VerifyScopeTests
{
    private static readonly Dictionary<string, long> Before = new(StringComparer.OrdinalIgnoreCase)
    {
        ["STD_PULSES"] = 1344,
        ["STD_AI_SNIPPET"] = 2000,
    };

    [Fact]
    public void Without_a_boundary_the_whole_table_is_checked()
        => Assert.Equal("", MigrationSession.NewRowsOnly(null, "STD_PULSES"));

    [Fact]
    public void A_table_without_a_recorded_boundary_is_checked_whole()
        => Assert.Equal("", MigrationSession.NewRowsOnly(Before, "STD_OTHER"));

    [Fact]
    public void Only_ids_above_the_pre_commit_maximum_count_as_new()
        => Assert.Equal(" AND RECORD_ID > 1344", MigrationSession.NewRowsOnly(Before, "std_pulses"));   // 표 이름 대소문자 무관

    [Fact]
    public void An_empty_table_before_commit_means_every_row_is_new()
        => Assert.Equal(" AND RECORD_ID > 0", MigrationSession.NewRowsOnly(new Dictionary<string, long> { ["STD_A"] = 0 }, "STD_A"));

    [Fact]
    public void The_orphan_query_skips_zero_references_and_applies_the_row_range_to_the_child_alias()
    {
        var sql = MigrationSession.OrphanCountSql("STD_PULSES", "FIRST_SEG_ID", "STD_PULSE_SEGMENTS",
                                                  MigrationSession.NewRowsOnly(Before, "STD_PULSES"));

        Assert.Contains("c.[FIRST_SEG_ID] <> 0", sql);                 // 0 = 「참조 없음」
        Assert.Contains("pp.RECORD_ID = c.[FIRST_SEG_ID]", sql);        // 부모 실재 확인
        Assert.EndsWith(" AND c.RECORD_ID > 1344", sql);                 // 범위는 자식 별칭에 걸린다(부모 별칭 pp 가 아니다)
        Assert.DoesNotContain("pp.c.RECORD_ID", sql);
    }

    [Fact]
    public void The_orphan_query_without_a_range_checks_every_row()
    {
        var sql = MigrationSession.OrphanCountSql("STD_A", "REF_B", "STD_B", "");

        Assert.DoesNotContain("c.RECORD_ID >", sql);
        Assert.DoesNotContain("c.RECORD_ID <=", sql);
    }

    [Fact]
    public void The_legacy_orphan_note_uses_the_complementary_range()
    {
        var sql = MigrationSession.OrphanCountSql("STD_PULSES", "FIRST_SEG_ID", "STD_PULSE_SEGMENTS", " AND RECORD_ID <= 1344");

        Assert.EndsWith(" AND c.RECORD_ID <= 1344", sql);
    }

    [Fact]
    public void The_derived_child_query_counts_only_new_snippets_and_their_spectrograms_when_scoped()
    {
        var sql = MigrationSession.DerivedChildCountSql(Before);

        Assert.Contains("RECORD_ID > 2000", sql);
        Assert.Contains("REF_STD_AI_SNIPPET_ID IN", sql);
    }

    [Fact]
    public void The_derived_child_query_counts_whole_tables_without_a_boundary()
        => Assert.Equal("SELECT (SELECT COUNT(*) FROM STD_AI_SNIPPET), (SELECT COUNT(*) FROM STD_AI_SPECTROGRAM)",
                        MigrationSession.DerivedChildCountSql(null));
}
