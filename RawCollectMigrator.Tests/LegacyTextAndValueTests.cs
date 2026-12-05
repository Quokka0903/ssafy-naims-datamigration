using System;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 이관되는 모든 문자열 값이 지나는 정규화 창구(LegacyText)와 그 곁의 작은 변환 도우미(DbValue · ExceptionText).
/// LegacyText 의 정책은 코드 머리 주석에 못 박혀 있다: 후행 공백·NUL 만 제거, 선행 공백은 보존, 빈 결과는 NULL 이 아니라 '',
/// 레거시 플레이스홀더('-')는 값. 이 규칙이 한 번이라도 어긋나면 dedup 키 대조·패딩 자체 검증이 함께 틀어진다.
/// </summary>
public sealed class LegacyTextAndValueTests
{
    // ── LegacyText ───────────────────────────────────────────────────

    [Theory]
    [InlineData("ASW                 ", "ASW")]        // char(20) 패딩
    [InlineData("A\0\0", "A")]                          // C 고정배열이 새어 든 NUL
    [InlineData("A \0 \0", "A")]                        // 공백·NUL 섞인 후행
    [InlineData("A B  ", "A B")]                        // 내부 공백은 값이다
    [InlineData("  들여쓰기  ", "  들여쓰기")]            // 선행 공백은 건드리지 않는다(자유 입력 필드의 의도일 수 있음)
    [InlineData("-", "-")]                              // 레거시 플레이스홀더는 값이다
    [InlineData("x\t", "x\t")]                          // SQL RTRIM 은 공백만 자른다 — 백필 SQL 과 같은 규칙(탭은 그대로)
    public void Normalize_follows_the_agreed_trim_policy(string input, string expected)
        => Assert.Equal(expected, LegacyText.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("      ")]
    [InlineData("\0\0\0")]
    public void Normalize_turns_empty_or_blank_only_input_into_an_empty_string_never_null(string? input)
        => Assert.Equal("", LegacyText.Normalize(input));

    [Fact]
    public void NormalizeValue_trims_strings_and_passes_every_other_type_through_untouched()
    {
        var bytes = new byte[] { 0x20, 0x00 };
        var when = new DateTime(2026, 12, 5, 13, 0, 0);

        Assert.Equal("KR", LegacyText.NormalizeValue("KR   "));
        Assert.Equal(42, LegacyText.NormalizeValue(42));
        Assert.Equal(1.5d, LegacyText.NormalizeValue(1.5d));
        Assert.Equal(when, LegacyText.NormalizeValue(when));
        Assert.Same(bytes, LegacyText.NormalizeValue(bytes));          // blob 은 공백처럼 보여도 값이다 — 건드리지 않는다
        Assert.Null(LegacyText.NormalizeValue(null));                  // null 은 null 로 보존(Normalize 와 다름)
        Assert.Same(DBNull.Value, LegacyText.NormalizeValue(DBNull.Value));
    }

    [Theory]
    [InlineData("   ", true)]
    [InlineData("\0\0", true)]
    [InlineData(" \0 ", true)]
    [InlineData("", false)]            // 이미 정규화된 상태
    [InlineData("x ", false)]
    [InlineData(" x", false)]
    public void IsBlankPadded_detects_whitespace_only_strings(string value, bool expected)
        => Assert.Equal(expected, LegacyText.IsBlankPadded(value));

    [Fact]
    public void IsBlankPadded_is_false_for_non_strings_and_null()
    {
        Assert.False(LegacyText.IsBlankPadded(null));
        Assert.False(LegacyText.IsBlankPadded(DBNull.Value));
        Assert.False(LegacyText.IsBlankPadded(0));
    }

    [Fact]
    public void Normalized_output_is_stable_when_normalized_again()
    {
        foreach (var s in new[] { "ASW   ", "  x  ", "", "\0", "a b \0 " })
        {
            var once = LegacyText.Normalize(s);
            Assert.Equal(once, LegacyText.Normalize(once));
            Assert.False(LegacyText.IsBlankPadded(once));              // 정규화 결과에는 「공백만」 유형이 남지 않는다
        }
    }

    // ── DbValue ──────────────────────────────────────────────────────

    [Theory]
    [InlineData((byte)1)] [InlineData((short)1)] [InlineData(1)] [InlineData(1L)]
    [InlineData(1.5f)] [InlineData(1.5d)]
    public void IsNumeric_accepts_the_numeric_clr_types(object value) => Assert.True(DbValue.IsNumeric(value));

    [Fact]
    public void IsNumeric_rejects_strings_booleans_dates_and_null()
    {
        Assert.False(DbValue.IsNumeric("5"));
        Assert.False(DbValue.IsNumeric(true));
        Assert.False(DbValue.IsNumeric(DateTime.Now));
        Assert.False(DbValue.IsNumeric((object?)null));   // 형변환 없이 null 이면 IsNumeric(TargetColumn) 오버로드가 골라진다
        Assert.False(DbValue.IsNumeric(DBNull.Value));
        Assert.True(DbValue.IsNumeric(12.5m));
    }

    [Theory]
    [InlineData(null, 5, "")]
    [InlineData("", 5, "")]
    [InlineData("abc", 5, "abc")]
    [InlineData("abcde", 5, "abcde")]        // 딱 맞으면 그대로
    [InlineData("abcdef", 5, "abcde…")]
    public void Trunc_shortens_only_when_over_the_limit(string? input, int n, string expected)
        => Assert.Equal(expected, DbValue.Trunc(input, n));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("0", 0)]
    [InlineData(" 2 ", 2)]
    [InlineData("T", 1)]
    [InlineData("t", 1)]
    [InlineData("Y", 1)]
    [InlineData("y", 1)]
    [InlineData("N", 0)]
    [InlineData("F", 0)]
    [InlineData("", 0)]
    [InlineData("   ", 0)]
    public void FlagToInt_reads_numbers_and_legacy_T_Y_flags(string input, int expected)
        => Assert.Equal(expected, DbValue.FlagToInt(input));

    [Fact]
    public void ToLong_returns_the_zero_sentinel_for_missing_or_unparseable_values_and_parses_the_rest()
    {
        Assert.Equal(0, DbValue.ToLong(null));
        Assert.Equal(0, DbValue.ToLong(DBNull.Value));
        Assert.Equal(0, DbValue.ToLong("abc"));
        Assert.Equal(12, DbValue.ToLong("12"));
        Assert.Equal(12, DbValue.ToLong(12));
        Assert.Equal(100000001, DbValue.ToLong(100000001L));
        Assert.Equal(12, DbValue.ToLong(12m));   // Oracle NUMBER 가 decimal 로 올 때
    }

    [Theory]
    [InlineData("int", true)]
    [InlineData("INT", true)]               // 대소문자 무관
    [InlineData("bigint", true)]
    [InlineData("real", true)]
    [InlineData("decimal", true)]
    [InlineData("varchar", false)]
    [InlineData("datetime2", false)]
    [InlineData("varbinary", false)]
    public void IsNumeric_for_target_columns_is_decided_by_the_sql_type_name(string type, bool expected)
        => Assert.Equal(expected, DbValue.IsNumeric(new TargetColumn { Name = "C", DataType = type }));

    // ── ExceptionText ────────────────────────────────────────────────

    [Fact]
    public void Describe_prints_type_and_message_for_a_single_exception()
        => Assert.Equal("[InvalidOperationException] 막혔다", ExceptionText.Describe(new InvalidOperationException("막혔다")));

    [Fact]
    public void Describe_unrolls_the_inner_exception_chain_outside_in()
    {
        var ex = new InvalidOperationException("바깥", new ArgumentException("안쪽", new TimeoutException("가장 안쪽")));

        var text = ExceptionText.Describe(ex);

        Assert.Equal("[InvalidOperationException] 바깥\n  ↳ [ArgumentException] 안쪽\n  ↳ [TimeoutException] 가장 안쪽", text);
    }

    [Fact]
    public void Describe_does_not_repeat_an_identical_line()
    {
        // 같은 형식·같은 메시지가 겹치면 한 번만(TypeInitializationException 류가 같은 문구를 되풀이한다)
        var ex = new InvalidOperationException("같은 말", new InvalidOperationException("같은 말"));

        Assert.Equal("[InvalidOperationException] 같은 말", ExceptionText.Describe(ex));
    }
}
