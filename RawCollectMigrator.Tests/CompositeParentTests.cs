using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

public sealed class CompositeParentTests
{
    private static readonly ForeignKeyLink Parent = new("CLASS_ID", "CLASSES", "REF_STD_CLASSES_ID");
    private static readonly TablePlan Plan = new()
    {
        SourceTable = "TRANSIENT", TargetTable = "STD_TRANSIENT", SourcePk = "TR_ID",
        ForeignKeys = [Parent], SubtreeParentColumn = "CLASS_ID", DedupKeyColumns = ["TR_NAME"],
    };

    private static InsertValueBuilder Builder(IdRemapper? ids = null, DbToDbOptions? options = null) =>
        new(options ?? new(), _ => { }, new CryptoContext(), ids ?? new(),
            TargetProfile.ForGeneration(SchemaGeneration.Final1), null);

    [Theory]
    [InlineData(false, false, true, true)] // 부모 0행 없는 FK: INSERT는 NULL
    [InlineData(false, true, true, false)] // 부모 0행 있음: INSERT는 0
    [InlineData(true, false, false, false)] // FK 제약 없음: INSERT는 0
    public void No_reference_parent_matches_the_value_actually_inserted(
        bool noConstraint, bool zeroRow, bool nullable, bool expectNull)
    {
        var tc = new TargetColumn
        {
            Name = Parent.TargetColumn, DataType = "int", IsNullable = nullable,
            FkParentTable = noConstraint ? "" : "STD_CLASSES", FkParentHasZeroRow = zeroRow,
        };
        foreach (var raw in new object?[] { 0L, null, DBNull.Value })
        {
            var row = new Dictionary<string, object?> { [Parent.SourceColumn] = raw };
            var builder = Builder();
            Assert.True(builder.TryResolveCompositeParent(Plan, tc, Parent, row, 1, out var parent));
            var (columns, values) = builder.BuildInsert(Plan, [tc], new Dictionary<string, string>(), row, 1);
            if (expectNull)
            {
                Assert.IsType<DBNull>(parent);
                Assert.Empty(columns); // DEFAULT 없는 nullable 열은 생략되어 NULL이 된다.
            }
            else
            {
                Assert.Equal(0L, parent);
                Assert.Equal(Parent.TargetColumn, Assert.Single(columns));
                Assert.Equal(parent, Assert.Single(values));
            }
        }
    }

    [Fact]
    public void Mapped_parent_uses_target_id_but_missing_positive_parent_is_not_matched_as_null()
    {
        var ids = new IdRemapper();
        ids.Add("CLASSES", 2, 42);
        var builder = Builder(ids);
        var tc = new TargetColumn { Name = Parent.TargetColumn, IsNullable = true, FkParentTable = "STD_CLASSES" };
        var row = new Dictionary<string, object?> { [Parent.SourceColumn] = 2L };
        Assert.True(builder.TryResolveCompositeParent(Plan, tc, Parent, row, 1, out var parent));
        Assert.Equal(42L, parent);
        row[Parent.SourceColumn] = 3L;
        Assert.False(builder.TryResolveCompositeParent(Plan, tc, Parent, row, 1, out _));
    }

    [Theory]
    [InlineData(false, false)] // 0과 NULL을 모두 넣을 수 없음
    [InlineData(true, true)] // NULL은 생략되어 DEFAULT가 적용되므로 단정 불가
    public void Uninsertable_or_defaulted_parent_does_not_produce_a_lookup(bool nullable, bool hasDefault)
    {
        var tc = new TargetColumn
        {
            Name = Parent.TargetColumn, IsNullable = nullable, HasDefault = hasDefault,
            FkParentTable = "STD_CLASSES",
        };
        var row = new Dictionary<string, object?> { [Parent.SourceColumn] = 0L };
        Assert.False(Builder().TryResolveCompositeParent(Plan, tc, Parent, row, 1, out _));
    }
}
