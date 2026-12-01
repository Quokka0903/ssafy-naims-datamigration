using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Features.DbToDb.Services.Spectrogram;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 그램 blob 안 16바이트 시각값의 <b>바이트 레이아웃</b>을 못 박는다 — [찾기:그램시각].
///
/// <para><b>왜 왕복 시험으로는 안 되는가.</b> 2026-11-30 까지 우리는 Win32 <c>SYSTEMTIME</c>
/// 레이아웃(연·월·<b>요일</b>·일·시·분·초·<b>밀리초</b>)으로 적고 <b>같은 레이아웃으로 되읽었다</b>.
/// 우리끼리는 왕복이 맞으니 시험이 전부 통과했다. 그런데 NAIMS2 는 261008 에 판독을
/// ODBC <c>SQL_TIMESTAMP_STRUCT</c> 하나로 고정했고(자동 판별·폴백 제거), 두 레이아웃은
/// <b>크기가 같은 16바이트</b>라 길이로도 안 걸린다. 그래서 레이아웃은 왕복이 아니라
/// <b>우리 밖의 규격</b>으로 고정해야 한다.</para>
///
/// <para>그래서 이 시험은 우리 판독기를 쓰지 않는다. 정본
/// (<c>260128_svn/AIATUSW/Common/Time/GramTimestampCodec.cs</c> ·
/// <c>GramTimestampCodecSqlTimestamp</c>)의 오프셋을 <b>여기에 직접 적어</b> 그것으로 읽는다:
/// 0 연 / 2 월 / 4 일 / 6 시 / 8 분 / 10 초(각 uint16, 리틀엔디언) / 12 fraction(uint32, 나노초).</para>
/// </summary>
public class GramTimestampLayoutTests
{
    /// <summary>화요일이다 — 종전 레이아웃이면 오프셋 4 에 요일 2 가 들어간다.</summary>
    private static readonly DateTime Sample =
        new DateTime(2026, 11, 10, 10, 14, 56, DateTimeKind.Utc).AddTicks(1_234_567);

    // ── 정본 판독기(시험 안에 규격을 직접 적는다) ────────────────

    private static ushort U16(byte[] b, int off) => (ushort)(b[off] | (b[off + 1] << 8));

    private static uint U32(byte[] b, int off) =>
        (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));

    /// <summary>정본 규격 그대로 읽는다(우리 코드 미사용). fraction 은 나노초다.</summary>
    private static DateTime ReadBySpec(byte[] b, int off)
    {
        ushort year = U16(b, off);
        ushort month = U16(b, off + 2);
        ushort day = U16(b, off + 4);
        ushort hour = U16(b, off + 6);
        ushort minute = U16(b, off + 8);
        ushort second = U16(b, off + 10);
        uint fractionNs = U32(b, off + 12);

        Assert.InRange(fractionNs, 0u, 999_999_999u);
        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc)
            .AddTicks(fractionNs / 100);
    }

    private static byte[] WriteOne(DateTime dt)
    {
        var buf = new byte[GramTimestamp.SizeBytes];
        int pos = 0;
        GramTimestamp.Write(buf, ref pos, dt);
        Assert.Equal(GramTimestamp.SizeBytes, pos);
        return buf;
    }

    // ── 시험 ─────────────────────────────────────────────────────

    [Fact]
    public void 자리마다_정본_필드가_들어간다()
    {
        var b = WriteOne(Sample);

        Assert.Equal(2026, U16(b, 0));
        Assert.Equal(11, U16(b, 2));
        Assert.Equal(10, U16(b, 4));     // 일 — 종전 레이아웃이면 여기에 요일이 들어갔다
        Assert.Equal(10, U16(b, 6));     // 시
        Assert.Equal(14, U16(b, 8));
        Assert.Equal(56, U16(b, 10));
        Assert.Equal(123_456_700u, U32(b, 12));   // 1,234,567 틱 → 나노초
    }

    [Fact]
    public void 오프셋4는_요일이_아니다()
    {
        // 종전 결함을 직접 겨눈다: Sample 은 화요일(DayOfWeek=2)이고 일자는 10 이다.
        //   옛 SYSTEMTIME 레이아웃으로 적히면 오프셋 4 가 2 가 된다.
        Assert.Equal(DayOfWeek.Tuesday, Sample.DayOfWeek);
        Assert.NotEqual((ushort)(int)Sample.DayOfWeek, U16(WriteOne(Sample), 4));
    }

    [Fact]
    public void fraction은_100의_배수다()
    {
        // datetime2(7) 가 정본 단위라 100 ns 미만 자리는 쓰지 않는다(정본 주석과 같은 규약).
        Assert.Equal(0u, U32(WriteOne(Sample), 12) % 100);
    }

    [Fact]
    public void 정본_규격으로_읽으면_100ns까지_돌아온다()
    {
        Assert.Equal(Sample, ReadBySpec(WriteOne(Sample), 0));
    }

    [Theory]
    [InlineData(2026, 11, 1, 0, 0, 0, 0L)]          // 일요일 + 1일 — 옛 레이아웃이면 「시각 없음」이 된다
    [InlineData(2026, 11, 30, 23, 59, 59, 9_999_999L)]  // 일자 30 — 옛 레이아웃이면 시가 30 이 돼 걸러진다
    [InlineData(2000, 2, 29, 12, 0, 0, 1L)]         // 윤일 + 1틱
    public void 경계값도_왕복한다(int y, int mo, int d, int h, int mi, int s, long extraTicks)
    {
        var dt = new DateTime(y, mo, d, h, mi, s, DateTimeKind.Utc).AddTicks(extraTicks);
        Assert.Equal(dt, ReadBySpec(WriteOne(dt), 0));
    }

    [Fact]
    public void 우리_판독기도_정본과_같은_값을_낸다()
    {
        // 기록·판독이 한 레이아웃이라는 것까지 확인한다(왕복만으로는 부족하지만 필요하다).
        Assert.Equal(Sample, GramTimestamp.Read(WriteOne(Sample), 0));
    }

    [Fact]
    public void 깨진_달력값은_예외가_아니라_MinValue_다()
    {
        var b = WriteOne(Sample);
        b[4] = 0; b[5] = 0;                       // 일 = 0
        Assert.Equal(DateTime.MinValue, GramTimestamp.Read(b, 0));
    }

    // ── 실제 blob 두 종류 ─────────────────────────────────────────

    [Fact]
    public void R8_그램의_헤더와_첫프레임_시각이_정본으로_읽힌다()
    {
        const int Frames = 4, Bins = 3;
        var det = new DateTime(2026, 11, 10);
        var g = new LegacyGrm
        {
            Kind = LegacyGrmKind.NbSnippet,
            GramTag = "L",
            FrameCount = Frames,
            BinCount = Bins,
            StartFreq = 10f,
            EndFreq = 70f,
            Resolution = 10f,
            StartTimeMs = 36_896_000,             // 10:14:56
            EndTimeMs = 36_996_000,               // 10:16:36
            DetDate = det,
            Amplitude = new float[Frames * Bins],
        };

        var r = GramConverter.ToR8(g);
        Assert.True(r.Ok, r.Message);

        var expectStart = det.AddMilliseconds(g.StartTimeMs);
        var expectEnd = det.AddMilliseconds(g.EndTimeMs);

        // 헤더: 태그 2B 뒤에 StartTS16 · EndTS16
        Assert.Equal(expectStart, ReadBySpec(r.Data, 2));
        Assert.Equal(expectEnd, ReadBySpec(r.Data, 2 + GramTimestamp.SizeBytes));

        // 첫 프레임 시각 = 시작 시각, 마지막 프레임 = 끝 시각(균등 분할)
        int frameBytes = GramTimestamp.SizeBytes + Bins * sizeof(float);
        Assert.Equal(expectStart, ReadBySpec(r.Data, GramHeader66.TotalSize));
        Assert.Equal(expectEnd, ReadBySpec(r.Data, GramHeader66.TotalSize + (Frames - 1) * frameBytes));
    }

    [Fact]
    public void S0_스펙트로그램_시각도_정본으로_읽힌다()
    {
        var sp = new SpectrogramResult(
            Amplitude: new float[6], BinCount: 2, FrameCount: 3,
            StartFreq: 0f, EndFreq: 100f, FramePerSec: 1f);
        var start = new DateTime(2026, 11, 10, 10, 14, 56, DateTimeKind.Utc).AddTicks(1_234_500);
        var end = start.AddSeconds(2);

        var blob = SpectrogramS0Codec.Serialize(sp, start, end);
        Assert.NotEmpty(blob);
        Assert.Equal((byte)'S', blob[0]);
        Assert.Equal((byte)'0', blob[1]);

        Assert.Equal(start, ReadBySpec(blob, 2));
        Assert.Equal(end, ReadBySpec(blob, 2 + GramTimestamp.SizeBytes));
        Assert.Equal(start, ReadBySpec(blob, SpectrogramS0Codec.HeaderBytes));

        // 마지막 프레임은 끝 시각에 정확히 닿아야 한다(간격 누적이면 1틱 모자란다).
        int frameBytes = GramTimestamp.SizeBytes + sp.BinCount * sizeof(float);
        Assert.Equal(end, ReadBySpec(blob, SpectrogramS0Codec.HeaderBytes + (sp.FrameCount - 1) * frameBytes));
    }
}
