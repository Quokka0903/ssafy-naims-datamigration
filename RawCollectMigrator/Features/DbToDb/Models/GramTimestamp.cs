using System.IO;

namespace RawCollectMigrator.Features.DbToDb.Models;

// [찾기:그램시각] [NAIMS-ISSUE:GRAM-TS-SQLSTRUCT]
/// <summary>
/// 그램 blob 안 <b>16바이트 시각값</b>의 단일 통로 — ODBC <c>SQL_TIMESTAMP_STRUCT</c>(리틀엔디언).
///
/// <para>레이아웃: 오프셋 0 연(uint16) / 2 월 / 4 <b>일</b> / 6 시 / 8 분 / 10 초(각 uint16) /
/// 12 <b>fraction(uint32, 나노초)</b>. <c>DayOfWeek</c> 슬롯은 <b>없다</b>.</para>
///
/// <para><b>정본</b>: NAIMS2 작업본 <c>260128_svn/AIATUSW/Common/Time/GramTimestampCodec.cs</c> 의
/// <c>GramTimestampCodecSqlTimestamp</c>. 판독 경로는 <c>Model/GramHeader66.ReadTimestampStruct</c> 다.</para>
///
/// <para><b>왜 바꿨는가 (2026-11-30).</b> 종전 우리 구현은 Win32 <c>SYSTEMTIME</c> 레이아웃
/// (연·월·<b>요일</b>·일·시·분·초·<b>밀리초</b>, 각 uint16)이었다. 두 레이아웃 모두 16바이트라
/// <b>길이로는 구분되지 않는다</b>. 그런데 NAIMS2 는 261008 에 자동 판별·폴백을 없애고 판독을
/// <c>SQL_TIMESTAMP_STRUCT</c> 하나로 고정했다(겹치는 구간에서 조용히 틀린 시각을 주는 쪽이 더 위험해서다).
/// 그래서 종전 레이아웃으로 적은 blob 을 클라이언트가 읽으면 자리가 한 칸씩 밀려
/// <b>일←요일 · 시←일 · 분←시 · 초←분 · fraction←(초 | 밀리초≪16)</b> 이 된다.
/// 요일 0(일요일)이거나 일자 ≥ 24 면 달력 검사에 걸려 「시각 없음」이 되지만,
/// 그 밖에는 <b>검사를 통과해 그럴듯한 엉뚱한 시각</b>이 된다
/// (예: <c>2026-11-10 10:14:56.123</c> → <c>2026-11-02 10:14:00.065…</c>). 날짜 분포상 대략 2/3 가 그렇다.</para>
///
/// <para>우리 판독기도 같은 종전 레이아웃이어서 <b>우리끼리는 왕복이 맞았고</b>, 그래서 왕복 시험이
/// 이것을 잡지 못했다. 레이아웃은 왕복이 아니라 <see cref="RawCollectMigrator"/> 밖의 규격으로
/// 고정해야 한다 — <c>GramTimestampLayoutTests</c> 가 정본 바이트열로 그 역할을 한다.</para>
///
/// <para>이미 옛 레이아웃으로 이관한 blob 은 NAIMS2 측 <c>Common/Migration/GramTimestampRewriter</c>
/// 로 변환할 수 있다(그 도구의 <c>LegacyGramTimestampReader</c> 가 우리 종전 출력과 같은 규격이다).
/// 단 그 변환은 이관 <b>뒤</b>에 돌려야 한다.</para>
/// </summary>
public static class GramTimestamp
{
    /// <summary>와이어 크기(바이트). 종전 SYSTEMTIME 레이아웃과 <b>같다</b> — 길이로는 못 가른다.</summary>
    public const int SizeBytes = 16;

    /// <summary>1초 = 10억 나노초. fraction 의 상한(이상이면 깨진 값).</summary>
    public const uint NanosecondsPerSecond = 1_000_000_000u;

    /// <summary>1 틱(100 ns) = 100 나노초.</summary>
    private const uint NanosecondsPerTick = 100u;

    // ── 기록 ─────────────────────────────────────────────────────

    /// <summary><paramref name="buf"/> 의 <paramref name="pos"/> 에 16바이트를 적고 pos 를 민다.</summary>
    public static void Write(byte[] buf, ref int pos, DateTime dt)
    {
        WriteUInt16(buf, ref pos, (ushort)dt.Year);
        WriteUInt16(buf, ref pos, (ushort)dt.Month);
        WriteUInt16(buf, ref pos, (ushort)dt.Day);
        WriteUInt16(buf, ref pos, (ushort)dt.Hour);
        WriteUInt16(buf, ref pos, (ushort)dt.Minute);
        WriteUInt16(buf, ref pos, (ushort)dt.Second);
        WriteUInt32(buf, ref pos, FractionNanoseconds(dt));
    }

    /// <summary>스트림에 16바이트를 적는다(<see cref="Write(byte[], ref int, DateTime)"/> 와 같은 레이아웃).</summary>
    public static void Write(BinaryWriter bw, DateTime dt)
    {
        bw.Write((ushort)dt.Year);
        bw.Write((ushort)dt.Month);
        bw.Write((ushort)dt.Day);
        bw.Write((ushort)dt.Hour);
        bw.Write((ushort)dt.Minute);
        bw.Write((ushort)dt.Second);
        bw.Write(FractionNanoseconds(dt));
    }

    /// <summary>초 미만을 나노초로. <c>datetime2(7)</c> 가 정본 단위라 항상 100 의 배수다.</summary>
    public static uint FractionNanoseconds(DateTime dt)
        => (uint)(dt.Ticks % TimeSpan.TicksPerSecond) * NanosecondsPerTick;

    // ── 판독 ─────────────────────────────────────────────────────

    /// <summary>
    /// 스트림에서 16바이트를 소비해 시각을 읽는다. 달력값으로 성립하지 않거나 fraction 이 범위를
    /// 벗어나면 <see cref="DateTime.MinValue"/> 를 돌려준다(예외 아님 — 손상 blob 에서 전시가 죽지 않게).
    /// 소비 바이트 수는 값이 비정상이어도 항상 16 이다(스트림 정렬이 깨지지 않는다).
    /// </summary>
    public static DateTime Read(BinaryReader br)
    {
        ushort year = br.ReadUInt16();
        ushort month = br.ReadUInt16();
        ushort day = br.ReadUInt16();
        ushort hour = br.ReadUInt16();
        ushort minute = br.ReadUInt16();
        ushort second = br.ReadUInt16();
        uint fraction = br.ReadUInt32();
        return Compose(year, month, day, hour, minute, second, fraction);
    }

    /// <summary><paramref name="buf"/> 의 <paramref name="offset"/> 에서 16바이트를 읽는다.</summary>
    public static DateTime Read(byte[] buf, int offset)
    {
        if (buf == null || offset < 0 || buf.Length - offset < SizeBytes) return DateTime.MinValue;
        return Compose(
            ReadUInt16(buf, offset), ReadUInt16(buf, offset + 2), ReadUInt16(buf, offset + 4),
            ReadUInt16(buf, offset + 6), ReadUInt16(buf, offset + 8), ReadUInt16(buf, offset + 10),
            (uint)(ReadUInt16(buf, offset + 12) | (ReadUInt16(buf, offset + 14) << 16)));
    }

    private static DateTime Compose(ushort year, ushort month, ushort day,
                                    ushort hour, ushort minute, ushort second, uint fraction)
    {
        if (year < 1 || year > 9999 || month < 1 || month > 12) return DateTime.MinValue;
        if (hour > 23 || minute > 59 || second > 59) return DateTime.MinValue;
        if (fraction >= NanosecondsPerSecond) return DateTime.MinValue;

        int daysInMonth;
        try { daysInMonth = DateTime.DaysInMonth(year, month); }
        catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
        if (day < 1 || day > daysInMonth) return DateTime.MinValue;

        return new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc)
            .AddTicks(fraction / NanosecondsPerTick);
    }

    // ── 바이트 조작 ──────────────────────────────────────────────

    private static void WriteUInt16(byte[] b, ref int pos, ushort v)
    {
        b[pos++] = (byte)(v & 0xFF);
        b[pos++] = (byte)((v >> 8) & 0xFF);
    }

    private static void WriteUInt32(byte[] b, ref int pos, uint v)
    {
        b[pos++] = (byte)(v & 0xFF);
        b[pos++] = (byte)((v >> 8) & 0xFF);
        b[pos++] = (byte)((v >> 16) & 0xFF);
        b[pos++] = (byte)((v >> 24) & 0xFF);
    }

    private static ushort ReadUInt16(byte[] b, int off) => (ushort)(b[off] | (b[off + 1] << 8));
}
