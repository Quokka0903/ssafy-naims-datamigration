using Microsoft.Data.SqlClient;
using System.Data;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

public sealed class CompositeRealKeyTests
{
    [Theory]
    [InlineData(4.2)]
    [InlineData(1.1)]
    [InlineData(2.2)]
    [InlineData(2.9)]
    public void Oracle_double_key_matches_the_value_stored_in_a_real_column(double source)
    {
        var column = new TargetColumn { Name = "FREQ_START", DataType = "real" };
        var stored = Assert.IsType<float>(ScalarConverter.ConvertScalar(source, column));
        Assert.NotEqual(source, (double)stored);
        var lookup = TargetRowStore.CompositeKeyValue(source, column);
        Assert.Equal(stored, Assert.IsType<float>(lookup));
        Assert.Equal(SqlDbType.Real, new SqlParameter("@key", lookup).SqlDbType);
    }

    [Theory]
    [InlineData("float")]
    [InlineData("decimal")]
    public void Other_numeric_keys_keep_their_existing_precision(string type)
    {
        const double Source = 1.100000000000001;
        var column = new TargetColumn { Name = "KEY", DataType = type };
        Assert.Equal(Source, Assert.IsType<double>(TargetRowStore.CompositeKeyValue(Source, column)));
    }

    [Fact]
    public void String_keys_are_not_truncated_or_reinterpreted()
    {
        var column = new TargetColumn { Name = "SEGMENT_NAME", DataType = "varchar", MaxLength = 1 };
        Assert.Equal("Segment_A", TargetRowStore.CompositeKeyValue("Segment_A", column));
        Assert.Equal("", TargetRowStore.CompositeKeyValue("", column));
        Assert.Equal(4.2, TargetRowStore.CompositeKeyValue(4.2, null));
    }
}
