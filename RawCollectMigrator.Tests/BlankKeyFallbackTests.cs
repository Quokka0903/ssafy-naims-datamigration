using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// PULSE_SEGMENTS 빈 이름 행의 대조 규칙(BlankKeyFallback). 소스 SEGMENT_ID 32~35 는 이름이 공백 16칸이라
/// 키가 비어 재실행마다 4행이 다시 들어갔다. 이름이 비는 행에 한해 변경시각을 키에 더해 대조한다.
/// 이름이 있는 행·NULL 이름은 이 규칙의 대상이 아니다(종전 동작 그대로).
/// </summary>
public sealed class BlankKeyFallbackTests
{
    private static readonly TablePlan Pulse =
        MigrationPlan.Defaults().Single(p => p.SourceTable == "PULSE_SEGMENTS");

    private static readonly string[] ExpectedExtra = ["CHNG_DATETIME"];
    private static readonly string[] ExpectedUsers = ["PULSE_SEGMENTS"];

    [Fact]
    public void Pulse_segments_plan_declares_the_blank_name_fallback_with_the_change_time()
    {
        Assert.NotNull(Pulse.BlankKeyFallback);
        Assert.Equal("SEGMENT_NAME", Pulse.BlankKeyFallback!.Column);
        Assert.Equal(ExpectedExtra, Pulse.BlankKeyFallback.ExtraColumns);
        Assert.Contains("SEGMENT_NAME", Pulse.DedupKeyColumns);   // 이름 있는 행의 기존 키는 그대로
    }

    [Fact]
    public void Only_pulse_segments_uses_it()
        => Assert.Equal(ExpectedUsers,
            MigrationPlan.Defaults().Where(p => p.BlankKeyFallback != null).Select(p => p.SourceTable).ToArray());

    [Fact]
    public void An_empty_name_turns_the_rule_on()
        => Assert.Same(Pulse.BlankKeyFallback, BlankKeyFallbackRule.Applies(Pulse, Keys(name: "")));

    [Fact]
    public void Column_name_match_ignores_case()
        => Assert.NotNull(BlankKeyFallbackRule.Applies(Pulse, new (string, object?)[] { ("segment_name", ""), ("FREQ_START", 0f) }));

    [Theory]
    [InlineData("CWFM300L_U_NULL")]
    [InlineData(" ")]   // 정규화 전의 값은 이 규칙이 보지 않는다(LegacyText 가 먼저 빈 문자열로 만든다)
    public void A_named_row_is_not_affected(string name)
        => Assert.Null(BlankKeyFallbackRule.Applies(Pulse, Keys(name)));

    [Fact]
    public void A_null_name_is_not_an_empty_name()
        => Assert.Null(BlankKeyFallbackRule.Applies(Pulse, Keys(name: null)));

    [Fact]
    public void Another_empty_key_column_alone_does_not_turn_it_on()
        => Assert.Null(BlankKeyFallbackRule.Applies(Pulse,
            new (string, object?)[] { ("SEGMENT_NAME", "X"), ("MODULATION", "") }));

    [Fact]
    public void A_plan_without_the_rule_never_applies()
    {
        var plain = MigrationPlan.Defaults().First(p => p.BlankKeyFallback == null && p.DedupKeyColumns.Count > 0);
        Assert.Null(BlankKeyFallbackRule.Applies(plain, new (string, object?)[] { (plain.DedupKeyColumns[0], "") }));
    }

    private static (string, object?)[] Keys(string? name) => new (string, object?)[]
    {
        ("SEGMENT_NAME", name), ("FREQ_START", 0f), ("FREQ_STOP", 0f), ("MODULATION", ""), ("SEG_LEN_MS_MIN", 312), ("SEG_LEN_MS_MAX", 312),
    };

    // ── 대체 키 추가 컬럼의 타겟 실재 검사(TableMigrator.MissingDedupColumns) ──

    private static HashSet<string> TargetHas(params string[] cols) => new(cols, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Missing_extra_column_of_the_fallback_is_reported_like_a_missing_key_column()
    {
        var have = TargetHas([.. Pulse.DedupKeyColumns]);          // 기존 키는 다 있고 CHNG_DATETIME 만 없는 타겟
        Assert.Equal(["CHNG_DATETIME"], TableMigrator.MissingDedupColumns(Pulse, have));
    }

    [Fact]
    public void Nothing_is_missing_when_keys_and_fallback_columns_exist()
    {
        var have = TargetHas([.. Pulse.DedupKeyColumns, "chng_datetime"]);   // 대소문자 무관
        Assert.Empty(TableMigrator.MissingDedupColumns(Pulse, have));
    }

    [Fact]
    public void Plans_without_fallback_are_checked_on_their_keys_only()
    {
        var plan = MigrationPlan.Defaults().First(p => p.BlankKeyFallback == null && p.DedupKeyColumns.Count > 0);
        var have = TargetHas([.. plan.DedupKeyColumns]);
        Assert.Empty(TableMigrator.MissingDedupColumns(plan, have));
        Assert.Equal([plan.DedupKeyColumns[0]], TableMigrator.MissingDedupColumns(plan, TargetHas([.. plan.DedupKeyColumns.Skip(1)])));
    }
}
