using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// INSERT 한 행 구성(<see cref="InsertValueBuilder.BuildInsert"/>)의 안전장치. 값 변환 규칙표(mapping_rules.json)에 닿지 않도록
/// 규칙에 없는 합성 테이블·컬럼으로 시험한다 — 여기서 고정하는 것은 「값이 없을 때 어떻게 하는가」「암호문을 통과시키지 않는가」.
/// </summary>
public sealed class InsertValueBuilderTests
{
    private static readonly TablePlan Plain = new() { SourceTable = "SYN_SRC", TargetTable = "STD_SYN_TARGET", SourcePk = "SYN_ID" };

    private static readonly string[] TwoColumns = ["COL_A", "COL_B"];

    private static InsertValueBuilder Builder(CryptoContext? crypto = null) =>
        new(new DbToDbOptions(), _ => { }, crypto ?? new CryptoContext(), new IdRemapper(),
            TargetProfile.ForGeneration(SchemaGeneration.Final1), null);

    private static Dictionary<string, string> Map(params (string Target, string Source)[] pairs) =>
        pairs.ToDictionary(p => p.Target, p => p.Source, StringComparer.OrdinalIgnoreCase);

    private static TargetColumn Col(string name, string type = "int", bool nullable = false, bool hasDefault = false) =>
        new() { Name = name, DataType = type, IsNullable = nullable, HasDefault = hasDefault };

    [Fact]
    public void Mapped_value_is_carried_into_the_insert_in_column_order()
    {
        var row = new Dictionary<string, object?> { ["SRC_A"] = 5, ["SRC_B"] = 9 };
        var (cols, vals) = Builder().BuildInsert(Plain, [Col("COL_A"), Col("COL_B")], Map(("COL_A", "SRC_A"), ("COL_B", "SRC_B")), row, 1);

        Assert.Equal(TwoColumns, cols);
        Assert.Equal(5L, Convert.ToInt64(vals[0]));
        Assert.Equal(9L, Convert.ToInt64(vals[1]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(typeof(DBNull))]
    public void Missing_value_for_a_nullable_column_is_left_out_not_sent_as_null(Type? kind)
    {
        // DBNull 을 보내면 SqlDbType 추정이 nvarchar 로 가 varbinary 열에서 터진다 — 열을 빼는 것이 늘 옳다.
        var row = new Dictionary<string, object?> { ["SRC_A"] = kind == null ? null : DBNull.Value };
        var (cols, vals) = Builder().BuildInsert(Plain, [Col("COL_A", nullable: true)], Map(("COL_A", "SRC_A")), row, 1);
        Assert.Empty(cols);
        Assert.Empty(vals);
    }

    [Fact]
    public void Missing_value_for_a_column_with_a_default_is_left_out_so_the_default_applies()
    {
        var row = new Dictionary<string, object?> { ["SRC_A"] = null };
        var (cols, _) = Builder().BuildInsert(Plain, [Col("COL_A", hasDefault: true)], Map(("COL_A", "SRC_A")), row, 1);
        Assert.Empty(cols);
    }

    [Fact]
    public void Missing_value_for_a_not_null_column_skips_the_row_with_the_not_null_category()
    {
        var row = new Dictionary<string, object?> { ["SRC_A"] = null };
        var skip = Assert.Throws<RowSkip>(() => Builder().BuildInsert(Plain, [Col("COL_A")], Map(("COL_A", "SRC_A")), row, 1));
        Assert.Equal(SkipKind.NotNull, skip.Category);
        Assert.Contains("COL_A", skip.Message);
    }

    [Fact]
    public void Undeclared_REF_id_column_is_never_copied_from_the_source()
    {
        // 재매핑 없이 소스 부모 PK 를 그대로 넣으면 엉뚱한 부모에 붙는다 — 선언 안 된 FK 는 막는다.
        var row = new Dictionary<string, object?> { ["REF_SYN_ID"] = 77 };
        var map = Map(("REF_SYN_ID", "REF_SYN_ID"));

        var skip = Assert.Throws<RowSkip>(() => Builder().BuildInsert(Plain, [Col("REF_SYN_ID")], map, row, 1));
        Assert.Equal(SkipKind.FkUndeclared, skip.Category);

        var (cols, _) = Builder().BuildInsert(Plain, [Col("REF_SYN_ID", nullable: true)], map, row, 1);
        Assert.Empty(cols);   // nullable 이면 값을 복사하지 않고 비운다
    }

    [Fact]
    public void Encrypted_source_column_without_a_decrypt_path_throws_instead_of_passing_ciphertext()
    {
        var plan = new TablePlan { SourceTable = "CLASSES", TargetTable = "STD_SYN_TARGET", SourcePk = "CLASS_ID" };
        var row = new Dictionary<string, object?> { ["CLASS_NAME"] = new byte[] { 1, 2, 3, 4 } };
        Assert.Throws<InvalidOperationException>(() =>
            Builder().BuildInsert(plan, [Col("CLASS_NAME", "varchar")], Map(("CLASS_NAME", "CLASS_NAME")), row, 3));
    }

    [Fact]
    public void Placeholder_decrypt_mode_fills_the_name_with_the_source_pk()
    {
        var crypto = new CryptoContext();
        crypto.UseFallback(DecryptMode.Placeholder);
        var plan = new TablePlan { SourceTable = "CLASSES", TargetTable = "STD_SYN_TARGET", SourcePk = "CLASS_ID" };
        var row = new Dictionary<string, object?> { ["CLASS_NAME"] = new byte[] { 1, 2, 3, 4 } };

        var (cols, vals) = Builder(crypto).BuildInsert(plan, [Col("CLASS_NAME", "varchar")], Map(("CLASS_NAME", "CLASS_NAME")), row, 3);

        Assert.Equal("CLASS_NAME", Assert.Single(cols));
        Assert.Equal("UNKNOWN_3", Assert.Single(vals));
    }

    [Fact]
    public void Target_only_column_with_no_source_and_no_default_is_not_invented()
    {
        // 소스에 대응이 없는 nullable 열에 임의 값을 채우지 않는다.
        var (cols, _) = Builder().BuildInsert(Plain, [Col("ONLY_TARGET", nullable: true)], Map(), new Dictionary<string, object?>(), 1);
        Assert.Empty(cols);
    }
}
