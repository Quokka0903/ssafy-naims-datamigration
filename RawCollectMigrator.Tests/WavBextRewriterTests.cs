using System.Buffers.Binary;
using System.IO;
using System.Globalization;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// D8(2026-12-14 승인) — 스니펫 원음 bext 보정. 기준은 NAIMS2 클라이언트의 읽기 규칙
/// (<c>TimestampWavCodec.TryFromBext</c>: 날짜 yyyy-MM-dd · 시각 HH:mm:ss 를 UTC 로 읽고 +9h, 초 미만은 TimeReference mod Fs)이다.
/// 여기서는 그 읽기 규칙을 그대로 옮겨 「이관기가 쓴 것을 클라이언트가 읽으면 원래 KST 가 나오는가」를 본다.
/// </summary>
public sealed class WavBextRewriterTests
{
    private const uint Fs = 8000;

    // ── 조립 도우미 ──────────────────────────────────────────────────────
    private static byte[] Chunk(string id, byte[] body)
    {
        var c = new byte[8 + body.Length + (body.Length & 1)];
        Encoding.ASCII.GetBytes(id, 0, 4, c, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(c.AsSpan(4), (uint)body.Length);
        body.CopyTo(c, 8);
        return c;
    }

    /// <summary>레거시 bext(858B): 하이픈 날짜·시각, TimeReference 0.</summary>
    private static byte[] LegacyBext(int size = 858)
    {
        var b = new byte[size];
        Encoding.ASCII.GetBytes("2019-11-26").CopyTo(b, 320);
        Encoding.ASCII.GetBytes("11-21-02").CopyTo(b, 330);
        return b;
    }

    private static byte[] Fmt()
    {
        var f = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(0), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(4), Fs);
        BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(8), Fs * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(14), 16);
        return f;
    }

    private static byte[] Samples(int n)
    {
        var s = new byte[n];
        for (int i = 0; i < n; i++) s[i] = (byte)(0x80 + (i * 7 % 61));   // 인쇄 불가 영역 위주 — 청크 오인 방지
        return s;
    }

    /// <summary>RIFF + [bext] + fmt + NDID + data(+trailing). 크기 필드는 기본적으로 정확하다.</summary>
    private static byte[] Wav(byte[]? bext, byte[] samples, byte[]? trailing = null,
                              int? declaredData = null, bool exactRiff = true)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("RIFF"));
        ms.Write(new byte[4]);
        ms.Write(Encoding.ASCII.GetBytes("WAVE"));
        if (bext != null) ms.Write(Chunk("bext", bext));
        ms.Write(Chunk("fmt ", Fmt()));
        ms.Write(Chunk("NDID", new byte[512]));
        ms.Write(Encoding.ASCII.GetBytes("data"));
        ms.Write(BitConverter.GetBytes(declaredData ?? samples.Length));
        ms.Write(samples);
        if (trailing != null) ms.Write(trailing);
        var r = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(4), (uint)(exactRiff ? r.Length - 8 : r.Length - 8 + 100));
        return r;
    }

    private static (int Off, int Len) Find(byte[] w, string id)
    {
        int off = 12;
        while (off + 8 <= w.Length)
        {
            string cid = Encoding.ASCII.GetString(w, off, 4);
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan(off + 4));
            if (cid == id) return (off + 8, len);
            if (cid == "data") break;
            off += 8 + len + (len & 1);
        }
        return (-1, 0);
    }

    /// <summary>클라이언트 <c>TryFromBext</c> 읽기 규칙의 복제(yyyy-MM-dd · HH:mm:ss 엄격, UTC → +9h, 초 미만 = TR mod Fs).</summary>
    private static DateTime? ClientReads(byte[] w, out long subSampleCount)
    {
        subSampleCount = 0;
        var (off, len) = Find(w, "bext");
        if (off < 0 || len < 602) return null;
        var body = w.AsSpan(off, len).ToArray();
        int shift = WavBextRewriter.IsReservedLayout(body) ? 2 : 0;
        string d = Encoding.ASCII.GetString(body, 320, 10).TrimEnd('\0').Trim();
        string t = Encoding.ASCII.GetString(body, 330, 8).TrimEnd('\0').Trim();
        if (!DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        if (!DateTime.TryParseExact(t, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var tod)) return null;
        ulong tr = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(338 + shift))
                 | ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(342 + shift)) << 32);
        var utc = date.Add(tod.TimeOfDay);
        // 문자 시각의 초와 TimeReference 의 정수 초가 1초 넘게 어긋나면 클라이언트가 경고한다 → 여기서는 어긋남 자체를 실패로 본다.
        var (fo, _) = Find(w, "fmt ");
        ulong fs = BinaryPrimitives.ReadUInt32LittleEndian(w.AsSpan(fo + 4));      // 파일 자신의 표본율
        if (tr != 0)
        {
            Assert.True(tr <= 86400UL * fs, "TimeReference 범위 밖");
            Assert.Equal((long)utc.TimeOfDay.TotalSeconds, (long)(tr / fs));
            subSampleCount = (long)(tr % fs);
        }
        return utc.AddHours(9);
    }

    // ── 시험 ─────────────────────────────────────────────────────────────

    [Fact]
    public void 레거시_하이픈_bext_는_클라이언트가_읽는_UTC_콜론_형식으로_다시_쓰이고_원래_KST_로_읽힌다()
    {
        var src = Wav(LegacyBext(), Samples(800));
        Assert.Null(ClientReads(src, out _));                       // 고치기 전: 클라이언트가 못 읽는다(→ 「지금」으로 그려짐)

        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        var r = WavBextRewriter.Fix(src, kst, startMicros: 250_000);

        Assert.Equal(WavBextRewriter.BextAction.Rewritten, r.Bext);
        var read = ClientReads(r.Data, out long sub);
        Assert.Equal(kst, read);
        Assert.Equal(Fs / 4, (ulong)sub);                           // 0.25 초 = 2000 샘플
    }

    [Fact]
    public void KST_자정_직후는_UTC_전날로_기록되고_클라이언트가_다시_다음날로_올린다()
    {
        var kst = new DateTime(2026, 12, 1, 3, 0, 0);
        var r = WavBextRewriter.Fix(Wav(LegacyBext(), Samples(100)), kst);
        var (off, _) = Find(r.Data, "bext");
        Assert.Equal("2026-11-30", Encoding.ASCII.GetString(r.Data, off + 320, 10));
        Assert.Equal("18:00:00", Encoding.ASCII.GetString(r.Data, off + 330, 8));
        Assert.Equal(kst, ClientReads(r.Data, out _));
    }

    [Fact]
    public void 샘플_데이터와_다른_청크는_그대로이고_RIFF_크기는_길이_빼기_8_이다()
    {
        var samples = Samples(801);                                  // 홀수 길이: 패딩 경로
        var src = Wav(LegacyBext(), samples, exactRiff: false);      // RIFF 크기도 틀린 파일
        var r = WavBextRewriter.Fix(src, new DateTime(2026, 12, 1, 10, 0, 0));

        Assert.Equal((uint)(r.Data.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(r.Data.AsSpan(4)));
        var (d, len) = Find(r.Data, "data");
        Assert.Equal(samples, r.Data.AsSpan(d, len).ToArray());
        var (n, nlen) = Find(r.Data, "NDID");
        Assert.Equal(512, nlen);
        Assert.True(n > 0);
        var (f, flen) = Find(r.Data, "fmt ");
        Assert.Equal(Fmt(), r.Data.AsSpan(f, flen).ToArray());
    }

    [Fact]
    public void 시각을_모르면_bext_는_바이트_그대로다()
    {
        var src = Wav(LegacyBext(), Samples(400));
        var r = WavBextRewriter.Fix(src, kstStart: null);
        Assert.Equal(WavBextRewriter.BextAction.Unchanged, r.Bext);
        Assert.Same(src, r.Data);                                    // 고칠 것이 없으면 복사조차 하지 않는다
    }

    [Fact]
    public void 시각을_몰라도_크기_필드가_어긋났으면_크기만_고친다()
    {
        var src = Wav(LegacyBext(), Samples(400), exactRiff: false);
        var r = WavBextRewriter.Fix(src, kstStart: null);
        Assert.Equal(WavBextRewriter.BextAction.Unchanged, r.Bext);
        Assert.True(r.SizesFixed);
        var (o1, _) = Find(src, "bext"); var (o2, _) = Find(r.Data, "bext");
        Assert.Equal(src.AsSpan(o1, 858).ToArray(), r.Data.AsSpan(o2, 858).ToArray());
    }

    [Fact]
    public void bext_가_없으면_표준_858B_로_새로_만든다()
    {
        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        var r = WavBextRewriter.Fix(Wav(null, Samples(400)), kst);
        Assert.Equal(WavBextRewriter.BextAction.Inserted, r.Bext);
        Assert.Equal(858, Find(r.Data, "bext").Len);
        Assert.Equal(kst, ClientReads(r.Data, out _));
        Assert.Equal(Encoding.ASCII.GetBytes("fmt "), r.Data.AsSpan(12 + 8 + 858, 4).ToArray());   // bext → fmt 순서
    }

    [Fact]
    public void 짧은_bext_는_클라이언트가_읽을_수_있는_크기로_넓힌다()
    {
        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        var r = WavBextRewriter.Fix(Wav(new byte[100], Samples(400)), kst);
        Assert.Equal(858, Find(r.Data, "bext").Len);
        Assert.Equal(kst, ClientReads(r.Data, out _));
    }

    [Fact]
    public void 예약_2B_배치_860B_는_TimeReference_가_340_에_쓰인다()
    {
        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        var r = WavBextRewriter.Fix(Wav(LegacyBext(860), Samples(400)), kst, 500_000);
        var (off, len) = Find(r.Data, "bext");
        Assert.Equal(860, len);
        long expect = (long)(1 * 3600 + 14 * 60 + 56) * Fs + Fs / 2;      // UTC 01:14:56.5
        Assert.Equal((uint)expect, BinaryPrimitives.ReadUInt32LittleEndian(r.Data.AsSpan(off + 340)));
        Assert.Equal(kst, ClientReads(r.Data, out long sub));
        Assert.Equal((long)Fs / 2, sub);
    }

    [Fact]
    public void data_선언이_실제보다_크면_실제_길이로_맞춘다_수집_중_잘린_파일()
    {
        var samples = Samples(1000);
        var src = Wav(LegacyBext(), samples, declaredData: 1000 + 1388);
        var r = WavBextRewriter.Fix(src, kstStart: null);
        Assert.True(r.SizesFixed);
        var (d, len) = Find(r.Data, "data");
        Assert.Equal(1000, len);
        Assert.Equal((uint)(r.Data.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(r.Data.AsSpan(4)));
    }

    [Fact]
    public void data_선언이_실제보다_작고_뒤가_샘플이면_실제_길이로_맞춘다_헤더를_마무리하지_못한_파일()
    {
        var samples = Samples(1000);
        var src = Wav(LegacyBext(), samples.Take(600).ToArray(), trailing: samples.Skip(600).ToArray());
        var r = WavBextRewriter.Fix(src, kstStart: null);
        Assert.True(r.SizesFixed);
        Assert.Equal(1000, Find(r.Data, "data").Len);
    }

    [Fact]
    public void data_뒤에_정상_청크가_이어지면_data_크기는_건드리지_않는다()
    {
        var list = Chunk("LIST", Encoding.ASCII.GetBytes("INFOabcd"));
        var src = Wav(LegacyBext(), Samples(600), trailing: list);
        var r = WavBextRewriter.Fix(src, new DateTime(2026, 12, 1, 10, 0, 0));
        Assert.Equal(600, Find(r.Data, "data").Len);
        Assert.Equal(list, r.Data.AsSpan(r.Data.Length - list.Length).ToArray());
    }

    [Fact]
    public void 같은_입력은_같은_바이트이고_한_번_고친_것을_다시_고쳐도_변하지_않는다()
    {
        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        var src = Wav(LegacyBext(), Samples(801), exactRiff: false);
        var a = WavBextRewriter.Fix(src, kst, 123_456);
        var b = WavBextRewriter.Fix(src, kst, 123_456);
        Assert.Equal(a.Data, b.Data);
        var again = WavBextRewriter.Fix(a.Data, kst, 123_456);
        Assert.Equal(a.Data, again.Data);
        Assert.False(again.SizesFixed);
    }

    [Fact]
    public void 입력_원본_배열은_절대_바뀌지_않는다()
    {
        var src = Wav(LegacyBext(), Samples(801), exactRiff: false);
        var copy = (byte[])src.Clone();
        _ = WavBextRewriter.Fix(src, new DateTime(2026, 12, 1, 10, 0, 0), 5);
        Assert.Equal(copy, src);
    }

    /// <summary>
    /// 실제 레거시 wav(D:\NAIMS1_Ref, 없으면 Skip) 전부에 적용: 클라이언트 읽기 규칙으로 원래 KST 가 나오고,
    /// 샘플 영역은 한 바이트도 안 변하고, RIFF 크기가 길이−8 과 정확히 같아진다(클라이언트 <c>BwfFile.Read</c> 엄격 검사).
    /// 의도적으로 어긋난 실물 3개(수집 중 잘린 파일 2 · 헤더 미마감 1)가 여기서 걸러진다.
    /// </summary>
    [SkippableFact]
    public void 실제_레거시_wav_전부에_적용해도_샘플은_그대로이고_클라이언트가_읽는다()
    {
        const string Root = @"D:\NAIMS1_Ref";
        Skip.If(!Directory.Exists(Root), $"레거시 참고자료 없음: {Root}");
        var files = Directory.GetFiles(Root, "*.wav", SearchOption.AllDirectories);
        Skip.If(files.Length == 0, "wav 없음");

        var kst = new DateTime(2026, 12, 1, 10, 14, 56);
        int ok = 0;
        foreach (var f in files)
        {
            var src = File.ReadAllBytes(f);
            var nd = NdidChunk.TryRead(src);
            var r = WavBextRewriter.Fix(src, kst, nd?.StartMicros ?? 0);
            if (r.Note != null) continue;                              // RIFF 아님 등은 이 시험의 대상이 아니다

            Assert.Equal((uint)(r.Data.Length - 8), BinaryPrimitives.ReadUInt32LittleEndian(r.Data.AsSpan(4)));
            var (so, sl) = Find(src, "data"); var (no, nl) = Find(r.Data, "data");
            Assert.Equal(r.Data.Length - no, nl);                      // data 가 파일 끝까지
            Assert.True(src.AsSpan(so).SequenceEqual(r.Data.AsSpan(no)), $"샘플이 바뀜: {f}");
            Assert.Equal(kst, ClientReads(r.Data, out _));
            ok++;
        }
        Assert.True(ok > 0);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 1, 2, 3 })]
    public void RIFF_가_아니면_손대지_않는다(byte[] junk)
    {
        var r = WavBextRewriter.Fix(junk, new DateTime(2026, 12, 1));
        Assert.Equal(WavBextRewriter.BextAction.Unchanged, r.Bext);
        Assert.NotNull(r.Note);
    }
}
