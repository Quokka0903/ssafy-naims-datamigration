using System.IO;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 복호화 규칙 — 어느 컬럼을 암호문으로 보고 복호식으로 감싸는가, 복호 수단이 없을 때 값이 어떻게 되는가.
/// 여기가 어긋나면 암호문 바이트가 이름 컬럼에 그대로 들어가거나(감싸지 않음), 평문 컬럼이 깨진다(잘못 감쌈).
/// 값은 합성 데이터만 쓴다(실명 없음).
/// </summary>
public sealed class CryptoRuleTests : IDisposable
{
    private static readonly string[] OracleTables = { "CLASSES", "VESSEL_DATA", "ACTIVE_SONAR", "TRANSIENT" };
    private static readonly string[] NotEncryptedTables = { "OPERATOR", "PASSWORD", "ONA_209", "DATASET", "TARGET_INFO" };
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "naims_crypto_" + Guid.NewGuid().ToString("N"));
    public CryptoRuleTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 */ } }

    private static ColumnInfo Col(string name) => new() { Name = name, DataType = "RAW" };

    [Theory]
    [InlineData("CLASSES", "CLASS_NAME")]
    [InlineData("CLASSES", "CLASS_NAME_K")]
    [InlineData("CLASSES", "CLASS_NAME_ISUS90")]
    [InlineData("VESSEL_DATA", "VESSEL_NAME")]
    [InlineData("VESSEL_DATA", "VESSEL_NAME_K")]
    [InlineData("VESSEL_DATA", "VESSEL_NAME_ISUS90")]
    [InlineData("ACTIVE_SONAR", "SONAR_NAME")]
    [InlineData("ACTIVE_SONAR", "SONAR_NAME_ISUS90")]
    [InlineData("TRANSIENT", "TR_NAME")]
    public void Oracle_name_columns_are_all_treated_as_encrypted(string table, string column)
    {
        Assert.True(CryptoContext.IsEncrypted(DbProviderKind.Oracle, table, column));
        Assert.True(CryptoContext.IsEncrypted(DbProviderKind.Oracle, table.ToLowerInvariant(), column.ToLowerInvariant()));  // 대소문자 무관
    }

    [Fact]
    public void Oracle_and_MsSql_agree_on_which_required_columns_are_encrypted()
    {
        // 두 소스의 이관 대상 암호화 컬럼이 어긋나면 한쪽에서만 암호문이 새어 들어간다.
        var mssql = CryptoContext.EncryptedColumns.Where(c => c.Required).Select(c => $"{c.Table}.{c.Column}").OrderBy(x => x).ToList();
        foreach (var key in mssql)
        {
            var parts = key.Split('.');
            Assert.True(CryptoContext.IsEncrypted(DbProviderKind.Oracle, parts[0], parts[1]), $"{key} 가 Oracle 목록에 없다");
        }
        Assert.Equal(9, mssql.Count);
    }

    [Theory]
    [InlineData("CLASS_ID")]
    [InlineData("CLASS_TYPE")]
    [InlineData("RECORD_ID")]
    public void Ordinary_columns_are_not_wrapped(string column)
    {
        Assert.False(CryptoContext.IsEncrypted(DbProviderKind.Oracle, "CLASSES", column));
        Assert.False(CryptoContext.IsEncrypted(DbProviderKind.MsSql, "CLASSES", column));
    }

    [Fact]
    public void Oracle_requires_decryption_exactly_for_the_four_name_tables()
    {
        foreach (var t in OracleTables) Assert.True(CryptoContext.RequiresDecryption(DbProviderKind.Oracle, t), t);
        foreach (var t in NotEncryptedTables) Assert.False(CryptoContext.RequiresDecryption(DbProviderKind.Oracle, t), t);
    }

    [Fact]
    public void Without_a_discovered_template_the_select_stays_a_plain_column_so_the_caller_can_block()
    {
        var c = new CryptoContext();   // Mode = Unknown · 템플릿 없음
        Assert.Equal("\"CLASS_NAME\"", c.SelectExpression(DbProviderKind.Oracle, "CLASSES", Col("CLASS_NAME")));
        Assert.Equal("\"CLASS_NAME\"", c.DecryptExpressionOnly(DbProviderKind.Oracle, "CLASSES", Col("CLASS_NAME")));
    }

    [Fact]
    public void Decryption_switch_off_returns_the_raw_column_even_for_encrypted_ones()
    {
        var c = new CryptoContext { DecryptionEnabled = false };
        Assert.Equal("[CLASS_NAME]", c.SelectExpression(DbProviderKind.MsSql, "CLASSES", Col("CLASS_NAME")));
    }

    [Fact]
    public void Plain_columns_pass_through_unchanged()
    {
        var c = new CryptoContext();
        Assert.Equal("\"CLASS_ID\"", c.SelectExpression(DbProviderKind.Oracle, "CLASSES", Col("CLASS_ID")));
        Assert.Equal("[CLASS_ID]", c.SelectExpression(DbProviderKind.MsSql, "CLASSES", Col("CLASS_ID")));
    }

    [Fact]
    public void Unresolved_mode_refuses_to_pass_ciphertext_through_as_a_name()
    {
        var c = new CryptoContext();
        Assert.Throws<InvalidOperationException>(() => c.ResolveValue("CLASSES", "CLASS_NAME", new byte[] { 1, 2, 3 }, 5));
    }

    [Fact]
    public void Non_encrypted_values_are_returned_untouched_in_any_mode()
    {
        var c = new CryptoContext();
        Assert.Equal(42, c.ResolveValue("CLASSES", "CLASS_ID", 42, 5));
    }

    [Fact]
    public void Placeholder_mode_names_rows_by_source_pk_so_they_stay_findable()
    {
        var c = new CryptoContext();
        c.UseFallback(DecryptMode.Placeholder);
        Assert.Equal("UNKNOWN_17", c.ResolveValue("CLASSES", "CLASS_NAME", new byte[] { 9 }, 17));
    }

    [Fact]
    public void External_map_supplies_names_and_falls_back_to_placeholder_for_unlisted_rows()
    {
        var csv = Path.Combine(_dir, "names.csv");
        File.WriteAllText(csv, "PK,NAME\n# 주석\n1, 가상 클래스A \n2,\"Synthetic B\"\nbad,row", new UTF8Encoding(true));
        var c = new CryptoContext();
        Assert.Equal(2, c.LoadExternalMap("CLASSES", "CLASS_NAME", csv));   // 헤더·주석·잘못된 행은 무시
        c.UseFallback(DecryptMode.ExternalMap);

        Assert.Equal("가상 클래스A", c.ResolveValue("CLASSES", "CLASS_NAME", null, 1));
        Assert.Equal("Synthetic B", c.ResolveValue("CLASSES", "CLASS_NAME", null, 2));
        Assert.Equal("UNKNOWN_3", c.ResolveValue("CLASSES", "CLASS_NAME", null, 3));
    }

    [Theory]
    [InlineData(DecryptMode.Unknown)]
    [InlineData(DecryptMode.Blocked)]
    [InlineData(DecryptMode.SymmetricKey)]
    public void Only_external_map_and_placeholder_are_allowed_as_fallbacks(DecryptMode mode)
    {
        Assert.Throws<ArgumentException>(() => new CryptoContext().UseFallback(mode));
    }
}
