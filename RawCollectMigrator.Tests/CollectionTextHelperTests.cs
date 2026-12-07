using RawCollectMigrator.Features.Collection.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 수집 이관 INSERT 의 문자열 자르기·크기 표기. 컬럼 폭(varchar(10)·(150)·(45)…)을 넘으면 INSERT 가 잘림 오류로 터지고,
/// CHAR 패딩을 먼저 떼지 않으면 폭을 낭비해 식별 가능한 앞부분이 잘린다. 합성 값만 쓴다.
/// </summary>
public sealed class CollectionTextHelperTests
{
    [Theory]
    [InlineData("MISSION_A", 150, "MISSION_A")]
    [InlineData("MISSION_A          ", 150, "MISSION_A")]       // CHAR 패딩은 자르기 전에 뗀다
    [InlineData("ABCDEFGHIJ", 4, "ABCD")]                         // 폭 초과는 앞부분 유지
    [InlineData("ABCD      ", 4, "ABCD")]                         // 패딩 때문에 잘리지 않는다
    [InlineData("", 10, "")]
    public void Truncate_and_TruncateText_normalize_then_cut_from_the_front(string input, int max, string expected)
    {
        Assert.Equal(expected, CollectionRowInserter.Truncate(input, max));
        Assert.Equal(expected, CollectionRowInserter.TruncateText(input, max));
    }

    [Theory]
    [InlineData(@"\srv\share\MSU\mission_0001", 12, "mission_0001")]    // 경로는 뒤쪽(식별성 높은 쪽)을 남긴다
    [InlineData("short", 12, "short")]
    [InlineData("tail   ", 4, "tail")]
    public void TruncateRight_keeps_the_end_of_a_path(string input, int max, string expected)
    {
        Assert.Equal(expected, CollectionRowInserter.TruncateRight(input, max));
    }

    [Theory]
    [InlineData(0L, "0")]
    [InlineData(1023L, "1023")]
    [InlineData(1024L, "1K")]
    [InlineData(1024L * 1024 - 1, "1023K")]
    [InlineData(1024L * 1024, "1M")]
    [InlineData(1024L * 1024 * 1024 - 1, "1023M")]
    [InlineData(1024L * 1024 * 1024, "1G")]
    [InlineData(5L * 1024 * 1024 * 1024 * 1024, "5120G")]
    public void FormatBytesShort_uses_the_largest_whole_unit(long bytes, string expected)
    {
        Assert.Equal(expected, CollectionRowInserter.FormatBytesShort(bytes));
    }

    [Fact]
    public void Realistic_sizes_fit_the_varchar_10_file_size_column_without_losing_the_unit()
    {
        // 폭 10 안에 단위까지 들어가는 한계는 약 10억 GB(1EB) — 수집원음 폴더에는 닿을 수 없다. 100TB 까지만 본다.
        foreach (var b in new long[] { 0, 1, 1023, 1024, 10_000_000, 100L * 1024 * 1024 * 1024 * 1024 })
        {
            var text = CollectionRowInserter.FormatBytesShort(b);
            Assert.Equal(text, CollectionRowInserter.TruncateText(text, 10));
        }
    }
}
