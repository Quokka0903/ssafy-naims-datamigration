using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 「부모 단위 스킵」으로 재사용된 행의 RECORD_ID 복구(F3)가 어느 표에 적용되는지, 그리고 그 복구가
/// 소스에 내용이 같은 행이 있어도 행을 뭉개거나 엉뚱한 부모에 붙이지 않는지.
/// 실제 사례: SIGNATURES 소스 45행 중 PK 100000004·100000005 는 내용이 완전히 같고 타겟에도 쌍둥이가 둘 있다.
/// </summary>
public sealed class IdentityRecoveryGateTests
{
    [Theory]
    [InlineData("TR_FRAME")]
    [InlineData("SIGNATURES")]
    [InlineData("CHARACTERISTICS")]
    [InlineData("IMAGE_DATA")]
    [InlineData("signatures")]   // 대소문자 무관
    public void Tables_without_a_natural_key_use_identity_recovery(string table)
        => Assert.True(TableMigrator.UsesIdentityRecovery(table));

    [Theory]
    [InlineData("HARMONICS")]       // 자체 복합키(시그니처, HARM_NO)가 있다
    [InlineData("SIG_SNIPPET")]     // 링크 — FK 튜플로 대조
    [InlineData("TRANSIENT")]
    [InlineData("PULSES")]
    [InlineData("VESSEL_DATA")]
    public void Tables_with_their_own_dedup_are_left_alone(string table)
        => Assert.False(TableMigrator.UsesIdentityRecovery(table));

    private static readonly TargetColumn[] Columns =
    [
        new() { Name = "REF_STD_VESSEL_DATA_ID", DataType = "int" },
        new() { Name = "TYPE_NOISE", DataType = "varchar" },
        new() { Name = "SPL_AVG_DB", DataType = "real" },
    ];

    private static ReusedRowMatcher.Row Row(long id, params object?[] values) => new(id, values);

    [Fact]
    public void Distinguishable_signature_is_recovered_while_identical_twins_stay_unresolved()
    {
        // 소스: 7072 는 구분 가능, 100000004/5 는 내용이 같다(함정 312).
        var source = new[]
        {
            Row(7072, 316L, "RADIATED", 110.5d),
            Row(100000004, 312L, "FLOW", 95.25d),
            Row(100000005, 312L, "FLOW", 95.25d),
        };
        // 타겟: 7072 의 짝은 하나, FLOW 는 쌍둥이 둘(1588·1599).
        var target = new[]
        {
            Row(1590, 316, "RADIATED", 110.5f),
            Row(1588, 312, "FLOW", 95.25f),
            Row(1599, 312, "FLOW", 95.25f),
        };

        var match = ReusedRowMatcher.Match(Columns, source, target);

        Assert.Equal(1590, match[7072]);
        Assert.False(match.ContainsKey(100000004));   // 어느 쌍둥이인지 정할 근거가 없다 — 추측하지 않는다
        Assert.False(match.ContainsKey(100000005));
        Assert.Single(match);
    }

    [Fact]
    public void A_signature_missing_from_the_target_is_never_attached_to_a_look_alike_under_another_vessel()
    {
        // 같은 내용이라도 함정이 다르면 다른 행이다 — 함정 FK 도 저장값 대조에 들어 있다.
        var match = ReusedRowMatcher.Match(Columns,
            [Row(1, 312L, "FLOW", 95.25d)],
            [Row(1588, 999, "FLOW", 95.25f)]);

        Assert.Empty(match);
    }
}
