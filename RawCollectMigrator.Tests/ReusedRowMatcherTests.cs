using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

public sealed class ReusedRowMatcherTests
{
    private static readonly TargetColumn[] Columns =
    [new() { Name = "PARENT_ID", DataType = "int" }, new() { Name = "VALUE", DataType = "real" }];

    private static ReusedRowMatcher.Row Row(long id, params object?[] values) => new(id, values);

    [Fact]
    public void Unique_stored_values_recover_ids_without_using_row_order()
    {
        var match = ReusedRowMatcher.Match(Columns,
            [Row(1, 7L, 1.1d), Row(2, 8L, 1.1d)],
            [Row(42, 8, 1.1f), Row(41, 7, 1.1f)]);
        Assert.Equal(41, match[1]);
        Assert.Equal(42, match[2]);
    }

    [Fact]
    public void Duplicate_source_payload_never_collapses_two_source_rows_into_one_target()
    {
        Assert.Empty(ReusedRowMatcher.Match(Columns,
            [Row(1, 7, 1f), Row(2, 7, 1f)], [Row(41, 7, 1f)]));
    }

    [Fact]
    public void Duplicate_target_payload_is_not_resolved_by_minimum_id_or_order()
    {
        Assert.Empty(ReusedRowMatcher.Match(Columns,
            [Row(1, 7, 1f)], [Row(42, 7, 1f), Row(41, 7, 1f)]));
    }

    [Fact]
    public void Equal_features_with_distinct_preserved_change_times_remain_separate()
    {
        TargetColumn[] columns = [.. Columns, new() { Name = "CHNG_DATETIME", DataType = "datetime2" }];
        var first = new DateTime(2017, 11, 6, 17, 38, 15);
        var second = first.AddDays(1);
        var match = ReusedRowMatcher.Match(columns,
            [Row(1, 7, 1f, first), Row(2, 7, 1f, second)],
            [Row(42, 7, 1f, second), Row(41, 7, 1f, DateTime.SpecifyKind(first, DateTimeKind.Utc))]);
        Assert.Equal(41, match[1]);
        Assert.Equal(42, match[2]);
    }

    [Fact]
    public void Missing_or_changed_payload_does_not_guess_an_id()
    {
        Assert.Empty(ReusedRowMatcher.Match(Columns, [Row(1, 7, 1f)], [Row(41, 7, 2f)]));
    }

    [Fact]
    public void Empty_columns_and_duplicate_record_ids_cannot_prove_identity()
    {
        Assert.Empty(ReusedRowMatcher.Match([], [Row(1)], [Row(41)]));
        Assert.Empty(ReusedRowMatcher.Match(Columns,
            [Row(1, 7, 1f), Row(1, 8, 2f)], [Row(41, 7, 1f), Row(42, 8, 2f)]));
    }

    [Fact]
    public void Null_payload_is_distinct_from_zero_and_empty_string()
    {
        TargetColumn[] columns = [new() { Name = "VALUE", DataType = "varchar", MaxLength = 50 }];
        var match = ReusedRowMatcher.Match(columns,
            [Row(1, (object?)null), Row(2, ""), Row(3, "0")],
            [Row(41, DBNull.Value), Row(42, ""), Row(43, "0")]);
        Assert.Equal(41, match[1]);
        Assert.Equal(42, match[2]);
        Assert.Equal(43, match[3]);
    }
}
