using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// Quick 분석 단주기 목록(이진) 판독: 이벤트 레코드(307바이트) 뒤에 그 세그먼트 레코드(64바이트)들이 이어진다.
/// 남은 바이트가 이벤트 하나보다 적으면 끝으로 본다(C++ 는 ReadQuickShortPeriodEvent 가 0 이면 멈췄다).
/// </summary>
public static class QuickShortPeriodListReader
{
    /// <summary>세그먼트 수가 이보다 크면 깨진 파일로 본다.</summary>
    private const int MaxSegmentCount = 1_000_000;

    /// <summary>디렉터리 경로 칸 길이.</summary>
    private const int DirPathLength = 255;

    /// <summary>
    /// 파일 전체를 읽는다. dirPathEncoding 을 주면(한국어 Windows 면 보통 CP949) 경로 칸을 문자열로도 풀어 준다.
    /// </summary>
    public static List<(QuickShortPeriodEvent Event, List<QuickShortPeriodSegment> Segments)> ReadAll(
        string filePath, Encoding? dirPathEncoding = null)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs);
        var result = new List<(QuickShortPeriodEvent, List<QuickShortPeriodSegment>)>();

        while (fs.Length - fs.Position >= QuickShortPeriodEvent.ByteSize)
        {
            var ev = ReadEvent(br, dirPathEncoding);
            if (ev.SegmentCount < 0 || ev.SegmentCount > MaxSegmentCount)
                throw new InvalidDataException($"Invalid SegmentCount: {ev.SegmentCount}");
            if (fs.Length - fs.Position < (long)ev.SegmentCount * QuickShortPeriodSegment.ByteSize)
                throw new EndOfStreamException($"Not enough bytes for {ev.SegmentCount} segments.");

            var segs = new List<QuickShortPeriodSegment>(ev.SegmentCount);
            for (int i = 0; i < ev.SegmentCount; i++)
                segs.Add(ReadSegment(br));
            result.Add((ev, segs));
        }
        return result;
    }

    /// <summary>이벤트 레코드 하나(307바이트).</summary>
    public static QuickShortPeriodEvent ReadEvent(BinaryReader br, Encoding? dirPathEncoding = null)
    {
        if (br.BaseStream.Length - br.BaseStream.Position < QuickShortPeriodEvent.ByteSize)
            throw new EndOfStreamException($"EventRecord needs {QuickShortPeriodEvent.ByteSize} bytes.");

        int eventId = br.ReadInt32();
        long start = br.ReadInt64();
        long end = br.ReadInt64();
        long length = br.ReadInt64();
        uint type = br.ReadUInt32();
        int segCount = br.ReadInt32();
        int ai = br.ReadInt32();
        int tr = br.ReadInt32();
        int unknown = br.ReadInt32();
        uint manualOrAuto = br.ReadUInt32();
        byte[] dirRaw = br.ReadBytes(DirPathLength);
        if (dirRaw.Length != DirPathLength) throw new EndOfStreamException("DirPathRaw needs 255 bytes.");

        return new QuickShortPeriodEvent(eventId, start, end, length, type, segCount, ai, tr, unknown, manualOrAuto,
                                         dirRaw, DecodeDirPath(dirRaw, dirPathEncoding));
    }

    /// <summary>세그먼트 레코드 하나(64바이트).</summary>
    public static QuickShortPeriodSegment ReadSegment(BinaryReader br)
    {
        if (br.BaseStream.Length - br.BaseStream.Position < QuickShortPeriodSegment.ByteSize)
            throw new EndOfStreamException($"SegmentRecord needs {QuickShortPeriodSegment.ByteSize} bytes.");

        return new QuickShortPeriodSegment(
            SegmentId: br.ReadUInt32(), StartTime: br.ReadInt64(), EndTime: br.ReadInt64(), Length: br.ReadInt64(),
            LdaX: br.ReadSingle(), LdaY: br.ReadSingle(), DetectingType: br.ReadUInt32(), FrameCount: br.ReadUInt32(),
            StartFreq: br.ReadSingle(), EndFreq: br.ReadSingle(), Modulation: br.ReadInt32(),
            CenterFreq: br.ReadSingle(), BandWidth: br.ReadSingle());
    }

    /// <summary>경로 칸을 NUL 앞까지 푼다. 인코딩이 없거나 비었으면 null.</summary>
    private static string? DecodeDirPath(byte[] raw, Encoding? enc)
    {
        if (enc == null) return null;
        int nul = Array.IndexOf(raw, (byte)0);
        int len = nul >= 0 ? nul : raw.Length;
        return len > 0 ? enc.GetString(raw, 0, len) : null;
    }
}
