using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// [NAIMS-ISSUE:AI-GRAM-A0] 이미 R8 인 AI 그램을 A0(R10 — 프레임 TS 없음)으로 맞추는 규칙.
/// 12-14 이후 A0 본문은 프레임당 float[bin] 뿐이고 S0·L0 는 [TS16+float] 이다. 태그만 고쳐 쓰면 프레임이 16B 씩 밀려 오류 없이 잘못 그려진다.
/// </summary>
public class ArGramR10Tests
{
    private static void Ts(List<byte> o, DateTime t)
    {
        o.AddRange(BitConverter.GetBytes((short)t.Year));
        foreach (var v in new[] { t.Month, t.Day, t.Hour, t.Minute, t.Second }) o.AddRange(BitConverter.GetBytes((ushort)v));
        o.AddRange(BitConverter.GetBytes((uint)0));
    }

    /// <summary>66B 헤더 + 프레임. withTs 면 프레임마다 TS16 이 앞에 붙는다.</summary>
    private static byte[] Make(string tag, int frames, int bins, bool withTs, float integral = 0f)
    {
        var o = new List<byte> { (byte)tag[0], (byte)tag[1] };
        Ts(o, new DateTime(2026, 12, 14, 9, 0, 0));
        Ts(o, new DateTime(2026, 12, 14, 9, 0, 10));
        o.AddRange(BitConverter.GetBytes(frames));
        o.AddRange(BitConverter.GetBytes(integral));
        o.AddRange(BitConverter.GetBytes(1.0));
        o.AddRange(BitConverter.GetBytes(0.0));
        o.AddRange(BitConverter.GetBytes(100.0));
        Assert.Equal(66, o.Count);
        for (int f = 0; f < frames; f++)
        {
            if (withTs) Ts(o, new DateTime(2026, 12, 14, 9, 0, 1));
            for (int b = 0; b < bins; b++) o.AddRange(BitConverter.GetBytes((float)(f * 1000 + b)));
        }
        return o.ToArray();
    }

    private static float[] Floats(byte[] r8, int frames, int bins)
    {
        var a = new float[frames * bins];
        Buffer.BlockCopy(r8, 66, a, 0, a.Length * 4);
        return a;
    }

    [Fact]
    public void S0_with_frame_timestamps_becomes_A0_without_them()
    {
        var src = Make("S0", 3, 5, withTs: true);
        var r = GramConverter.ToArR10(src);
        Assert.Equal(66 + 3 * 5 * 4, r.Length);
        Assert.Equal((byte)'A', r[0]); Assert.Equal((byte)'0', r[1]);
        Assert.Equal(new float[] { 0, 1, 2, 3, 4, 1000, 1001, 1002, 1003, 1004, 2000, 2001, 2002, 2003, 2004 }, Floats(r, 3, 5));
    }

    [Fact]
    public void A0_already_R10_is_returned_as_is()
    {
        var src = Make("A0", 3, 5, withTs: false);
        Assert.Same(src, GramConverter.ToArR10(src));
    }

    [Fact]
    public void Old_A0_with_timestamps_is_recognised_only_by_the_1601_bin_length()
    {
        var old = Make("A0", 2, GramConverter.ArLegacyTsBins, withTs: true);
        var r = GramConverter.ToArR10(old);
        Assert.Equal(66 + 2 * GramConverter.ArLegacyTsBins * 4, r.Length);
        Assert.Equal(1000f, Floats(r, 2, GramConverter.ArLegacyTsBins)[GramConverter.ArLegacyTsBins]);
    }

    [Fact]
    public void Empty_integral_time_is_filled_from_span_over_frames()
    {
        var r = GramConverter.ToArR10(Make("L0", 4, 3, withTs: true, integral: 0f));
        Assert.Equal(10.0 / 4, BitConverter.ToSingle(r, 38), 3);   // 구간 10초 ÷ 4프레임
    }

    [Fact]
    public void Unreadable_body_is_left_alone()
    {
        var bad = Make("S0", 3, 5, withTs: true).Take(66 + 7).ToArray();   // 프레임 수로 나뉘지 않음
        Assert.Same(bad, GramConverter.ToArR10(bad));
    }

    [Theory]
    [InlineData("A0", 5 * 4, 0)]
    [InlineData("A0", 16 + 1601 * 4, 16)]
    [InlineData("S0", 5 * 4 + 16, 16)]
    public void Frame_timestamp_bytes_follow_the_tag_and_length_rule(string tag, long perFrame, int expected)
        => Assert.Equal(expected, GramConverter.FrameTsBytes(tag, perFrame));
}
