using System;
using System.IO;
using System.Linq;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// IdRemapper(소스 PK → 타겟 RECORD_ID 재매핑) 단위시험 — DB 없음.
/// FK 치환이 틀리면 자식이 엉뚱한 부모에 붙거나 조용히 빠진다.
/// </summary>
public sealed class IdRemapperTests
{
    [Fact]
    public void Translate_returns_mapped_id_and_is_case_insensitive_on_table()
    {
        var m = new IdRemapper();
        m.Add("CLASSES", 5, 105);
        Assert.Equal(105, m.Translate("classes", 5));
        Assert.Equal(105, m.Translate("CLASSES", "5"));
    }

    [Fact]
    public void Translate_null_dbnull_unparsable_and_unmapped_give_null()
    {
        var m = new IdRemapper();
        m.Add("CLASSES", 5, 105);
        Assert.Null(m.Translate("CLASSES", null));
        Assert.Null(m.Translate("CLASSES", DBNull.Value));
        Assert.Null(m.Translate("CLASSES", "abc"));
        Assert.Null(m.Translate("CLASSES", 6));          // 고아 FK — 예외 아님
        Assert.Null(m.Translate("OTHER", 5));            // 다른 표의 같은 ID 는 섞이지 않는다
    }

    [Fact]
    public void Translate_keeps_negative_sentinel_even_without_mapping()
    {
        var m = new IdRemapper();
        Assert.Equal(-1, m.Translate("CLASSES", -1));
    }

    [Fact]
    public void MarkReused_registers_mapping_only_when_target_id_known()
    {
        var m = new IdRemapper();
        m.MarkReused("A", 1, 11);
        m.MarkReused("A", 2);
        Assert.True(m.WasReused("A", 1));
        Assert.True(m.WasReused("A", 2));
        Assert.False(m.WasReused("A", 3));
        Assert.False(m.WasReused("B", 1));
        Assert.True(m.TryGet("A", 1, out var t) && t == 11);
        Assert.False(m.TryGet("A", 2, out _));
    }

    [Fact]
    public void Add_overwrites_and_counts_are_consistent()
    {
        var m = new IdRemapper();
        m.Add("A", 1, 10);
        m.Add("A", 1, 20);
        m.Add("B", 1, 30);
        Assert.Equal(1, m.Count("A"));
        Assert.Equal(0, m.Count("ZZZ"));
        Assert.Equal(2, m.TotalCount);
        Assert.Equal(20, m.Translate("A", 1));
    }

    [Fact]
    public void NormalizeKey_collapses_spaces_and_case()
    {
        Assert.Equal("SEJONG THE GREAT", IdRemapper.NormalizeKey("  sejong   The  great "));
        Assert.Equal("", IdRemapper.NormalizeKey("   "));
    }

    [Fact]
    public void IsLikelyTruncated_is_true_only_at_legacy_width()
    {
        Assert.True(IdRemapper.IsLikelyTruncated(new string('A', IdRemapper.LegacyNameWidth)));
        Assert.True(IdRemapper.IsLikelyTruncated(new string('A', IdRemapper.LegacyNameWidth) + "   "));
        Assert.False(IdRemapper.IsLikelyTruncated(new string('A', IdRemapper.LegacyNameWidth - 1)));
        // 끝 공백은 길이에 세지 않는다(CHAR 패딩)
        Assert.False(IdRemapper.IsLikelyTruncated(new string('A', IdRemapper.LegacyNameWidth - 1) + "   "));
    }

    [Fact]
    public void Save_then_Load_roundtrips_mappings_but_not_reused_flags()
    {
        var path = Path.Combine(Path.GetTempPath(), "idremap_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var m = new IdRemapper();
            m.Add("B", 2, 22);
            m.Add("A", 1, 11);
            m.MarkReused("A", 1);
            m.Save(path);

            var back = IdRemapper.Load(path);
            Assert.Equal(m.Entries().ToList(), back.Entries().ToList());
            Assert.Equal(2, back.TotalCount);
            Assert.False(back.WasReused("A", 1));   // 재사용 표시는 영속화하지 않는다
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void Load_missing_file_is_empty_and_bad_lines_are_ignored()
    {
        Assert.Equal(0, IdRemapper.Load(Path.Combine(Path.GetTempPath(), "nope_" + Guid.NewGuid().ToString("N"))).TotalCount);

        var path = Path.Combine(Path.GetTempPath(), "idremap_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            File.WriteAllText(path, "# h\n\nA,1,10\nbad\nA,x,3\nA,2,y\nA,3,30,extra\n");
            var m = IdRemapper.Load(path);
            Assert.Equal(1, m.TotalCount);
            Assert.Equal(10, m.Translate("A", 1));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
