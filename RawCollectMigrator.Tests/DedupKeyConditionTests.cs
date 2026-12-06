using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 복합키 대조 조건 만들기(<see cref="TargetRowStore.TryAddKeyConditions"/>) — 멱등성의 핵심.
/// 키가 비면 <b>대조하지 않고 INSERT</b> 한다(NULL 끼리 같은 행으로 잡혀 N 건이 1 건으로 붕괴하는 것을 막는 DEDUP-NULL-COLLAPSE 방어).
/// 예외는 계획이 BlankKeyFallback 을 선언한 컬럼의 <b>빈 문자열</b> 뿐이고, 그때는 변경시각을 키에 더한다.
/// 연결 없이(DB 없이) 조건 문자열·매개변수만 본다. 값은 합성이다.
/// </summary>
public sealed class DedupKeyConditionTests
{
    private static readonly TablePlan Plain = new()
    {
        SourceTable = "SYN_SRC", TargetTable = "STD_SYN", SourcePk = "SYN_ID", DedupKeyColumns = ["SYN_NAME"],
    };

    private static readonly TablePlan WithFallback = new()
    {
        SourceTable = "SYN_SEG", TargetTable = "STD_SYN_SEG", SourcePk = "SYN_ID", DedupKeyColumns = ["SEG_NAME"],
        BlankKeyFallback = new BlankKeyFallback("SEG_NAME", ["CHNG_DATETIME"]),
    };

    private static readonly Dictionary<string, string> NameMap = new(StringComparer.OrdinalIgnoreCase) { ["SYN_NAME"] = "SYN_NAME" };
    private static readonly Dictionary<string, string> SegMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SEG_NAME"] = "SEG_NAME", ["CHNG_DATETIME"] = "CHNG_DATETIME",
    };
    private static readonly string[] FallbackWhere = ["[SEG_NAME] = @k0", "[CHNG_DATETIME] = @k1"];
    private static readonly string[] SegKeys = ["SEG_NAME"];
    private static readonly string[] NameKeys = ["SYN_NAME"];

    private static (bool Ok, List<string> Where, List<(string Name, object Value)> Pars, List<string> Log, TableResult Result) Run(
        TablePlan plan, IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> map, IReadOnlyDictionary<string, object?> row)
    {
        var log = new List<string>();
        var result = new TableResult { Source = plan.SourceTable, Target = plan.TargetTable };
        var store = new TargetRowStore(new DbToDbOptions(), log.Add, new CryptoContext(), new IdRemapper(), null, null, null)
        { CurrentResult = result };
        var where = new List<string>();
        var pars = new List<(string Name, object Value)>();
        bool ok = store.TryAddKeyConditions(plan, keys, map, row, 1, [], where, pars);
        return (ok, where, pars, log, result);
    }

    [Fact]
    public void A_filled_key_becomes_an_equality_condition()
    {
        var r = Run(Plain, NameKeys, NameMap, new Dictionary<string, object?> { ["SYN_NAME"] = "ALPHA" });
        Assert.True(r.Ok);
        Assert.Equal("[SYN_NAME] = @k0", Assert.Single(r.Where));
        Assert.Equal("ALPHA", Assert.Single(r.Pars).Value);
    }

    [Fact]
    public void Char_padding_is_ignored_when_comparing_keys()
    {
        var r = Run(Plain, NameKeys, NameMap, new Dictionary<string, object?> { ["SYN_NAME"] = "ALPHA      " });
        Assert.Equal("ALPHA", Assert.Single(r.Pars).Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("      ")]
    public void A_blank_key_without_a_fallback_is_not_matched_so_blank_rows_do_not_collapse_into_one(string? raw)
    {
        var r = Run(Plain, NameKeys, NameMap, new Dictionary<string, object?> { ["SYN_NAME"] = raw });
        Assert.False(r.Ok);
        Assert.Equal(1, r.Result.DedupUnusableWarnings);
        Assert.Contains("SYN_NAME", Assert.Single(r.Log));
    }

    [Fact]
    public void An_unmapped_key_is_not_matched_and_the_warning_says_there_is_no_source_column()
    {
        var r = Run(Plain, NameKeys, new Dictionary<string, string>(), new Dictionary<string, object?>());
        Assert.False(r.Ok);
        Assert.Contains("대응 컬럼 없음", Assert.Single(r.Log));
    }

    [Fact]
    public void The_same_unusable_key_warns_once_per_table_but_is_counted_every_time()
    {
        var log = new List<string>();
        var result = new TableResult { Source = "SYN_SRC", Target = "STD_SYN" };
        var store = new TargetRowStore(new DbToDbOptions(), log.Add, new CryptoContext(), new IdRemapper(), null, null, null) { CurrentResult = result };
        for (int i = 0; i < 3; i++)
            store.TryAddKeyConditions(Plain, NameKeys, NameMap, new Dictionary<string, object?> { ["SYN_NAME"] = null }, i, [], [], []);
        Assert.Single(log);
        Assert.Equal(3, result.DedupUnusableWarnings);
    }

    [Fact]
    public void A_blank_declared_key_is_matched_as_empty_text_together_with_the_change_time()
    {
        var stamp = new DateTime(2026, 3, 4, 5, 6, 7);
        var r = Run(WithFallback, SegKeys, SegMap, new Dictionary<string, object?> { ["SEG_NAME"] = "                ", ["CHNG_DATETIME"] = stamp });

        Assert.True(r.Ok);
        Assert.Equal(FallbackWhere, r.Where);
        Assert.Equal("", r.Pars[0].Value);
        Assert.Equal(stamp, r.Pars[1].Value);
    }

    [Fact]
    public void A_filled_declared_key_does_not_pull_in_the_change_time()
    {
        var r = Run(WithFallback, SegKeys, SegMap, new Dictionary<string, object?> { ["SEG_NAME"] = "SEG1", ["CHNG_DATETIME"] = new DateTime(2026, 1, 1) });
        Assert.True(r.Ok);
        Assert.Equal("[SEG_NAME] = @k0", Assert.Single(r.Where));
    }

    [Fact]
    public void A_blank_declared_key_with_a_missing_change_time_falls_back_to_insert()
    {
        var r = Run(WithFallback, SegKeys, SegMap, new Dictionary<string, object?> { ["SEG_NAME"] = "", ["CHNG_DATETIME"] = null });
        Assert.False(r.Ok);
        Assert.Contains("CHNG_DATETIME", Assert.Single(r.Log));
    }

    [Fact]
    public void A_null_declared_key_is_still_not_matched_only_empty_text_gets_the_fallback()
    {
        var r = Run(WithFallback, SegKeys, SegMap, new Dictionary<string, object?> { ["SEG_NAME"] = null, ["CHNG_DATETIME"] = new DateTime(2026, 1, 1) });
        Assert.False(r.Ok);
    }
}
