using System;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 멱등 충돌 판정(ConflictHandler.SameForConflict) · 표시(ShowVal) 단위시험 — DB 없음.
/// 「같다」로 잘못 판정하면 소스와 다른 타겟 행이 충돌 목록에서 조용히 빠지고,
/// 「다르다」로 잘못 판정하면 사람이 볼 필요 없는 행이 목록(상한 300)을 채운다.
/// </summary>
public sealed class ConflictHandlerComparisonTests
{
    [Fact]
    public void Null_and_DBNull_are_the_same_but_differ_from_any_value()
    {
        Assert.True(ConflictHandler.SameForConflict(null, DBNull.Value));
        Assert.True(ConflictHandler.SameForConflict(DBNull.Value, null));
        Assert.False(ConflictHandler.SameForConflict(null, ""));
        Assert.False(ConflictHandler.SameForConflict(0, DBNull.Value));
    }

    [Fact]
    public void Bytes_compare_by_content()
    {
        Assert.True(ConflictHandler.SameForConflict(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3 }));
        Assert.False(ConflictHandler.SameForConflict(new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4 }));
        Assert.False(ConflictHandler.SameForConflict(new byte[] { 1, 2 }, new byte[] { 1, 2, 0 }));
    }

    [Fact]
    public void DateTime_differs_only_at_one_second_or_more()
    {
        var t = new DateTime(2026, 12, 6, 1, 0, 0);
        Assert.True(ConflictHandler.SameForConflict(t, t.AddMilliseconds(900)));
        Assert.True(ConflictHandler.SameForConflict(t.AddMilliseconds(900), t));
        Assert.False(ConflictHandler.SameForConflict(t, t.AddSeconds(1)));
        Assert.False(ConflictHandler.SameForConflict(t, t.AddMinutes(-5)));
    }

    [Fact]
    public void Numbers_tolerate_only_float_noise()
    {
        Assert.True(ConflictHandler.SameForConflict(1, 1L));
        Assert.True(ConflictHandler.SameForConflict(1.5f, 1.5));
        Assert.True(ConflictHandler.SameForConflict(1000000.0, 1000000.5));   // 상대 오차 1e-6 이내
        Assert.False(ConflictHandler.SameForConflict(1, 2));
        Assert.False(ConflictHandler.SameForConflict(0, 0.001));              // 작은 값은 절대 오차 1e-6 만 흡수
        Assert.True(ConflictHandler.SameForConflict(0, 1e-9));
        Assert.False(ConflictHandler.SameForConflict(1, 0));                  // DELETED 1 vs 0 같은 enum 차이는 충돌이다
    }

    [Fact]
    public void Strings_ignore_surrounding_whitespace_only()
    {
        Assert.True(ConflictHandler.SameForConflict("AB  ", "AB"));
        Assert.True(ConflictHandler.SameForConflict("  AB", "AB"));
        Assert.False(ConflictHandler.SameForConflict("A B", "AB"));
        Assert.False(ConflictHandler.SameForConflict("ab", "AB"));            // 대소문자는 값이다(서수 비교)
        Assert.True(ConflictHandler.SameForConflict("", "   "));
    }

    [Fact]
    public void Number_versus_text_falls_back_to_text_comparison()
    {
        Assert.True(ConflictHandler.SameForConflict(5, "5"));
        Assert.False(ConflictHandler.SameForConflict(5, "6"));
    }

    [Fact]
    public void ShowVal_summarizes_without_dumping_blobs()
    {
        Assert.Equal("(없음)", ConflictHandler.ShowVal(null));
        Assert.Equal("(없음)", ConflictHandler.ShowVal(DBNull.Value));
        Assert.Equal("(1,234 바이트)", ConflictHandler.ShowVal(new byte[1234]));
        Assert.Equal("2026-12-06 01:02:03", ConflictHandler.ShowVal(new DateTime(2026, 12, 6, 1, 2, 3)));
        Assert.Equal("42", ConflictHandler.ShowVal(42));
        Assert.Equal("가나다", ConflictHandler.ShowVal("가나다"));
    }
}
