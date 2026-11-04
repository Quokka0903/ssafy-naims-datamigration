using System.IO;
using RawCollectMigrator.Features.Naims1Files.Models;
using static RawCollectMigrator.Features.Naims1Files.Parsers.FixedWidthText;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 단주기 정밀분석 식별결과 파일 판독: 정밀분석/TR/tr_식별결과.cla · 정밀분석/AI/ai_식별결과.cla.
/// C++ 가 fprintf 로 쓴 고정폭 줄을 그 형식 문자열대로 잘라 읽는다(CP949).
/// 형식 근거: NAIMS1 APU 소스 FileReadWriteFunc.cpp(쓰는 쪽 fprintf) — D:\NAIMS1_Ref 참고자료 번들.
/// 파일이 없으면 null.
/// </summary>
public static class ClaFileReader
{
    /// <summary>헤더 줄 "%80s%30s%30s%30s%20s%8s%8s" 의 길이.</summary>
    private const int HeaderLength = 80 + 30 + 30 + 30 + 20 + 8 + 8;

    /// <summary>TR 세그먼트 줄: "%8d%8d%20s%30s%8d%16.7f" + "%80s%80s%2d%2d%8d%20s%2d" = 90 + 194.</summary>
    private const int TrSegmentLength = 284;

    /// <summary>
    /// TR 프레임 줄 끝의 "%2d%8d%2d"(DB적용여부 · DB적용ID · 스니펫적용여부) 길이.
    /// ※ N1toN2 판은 DB적용ID 를 10칸으로 읽어(합 14) 줄 끝 2바이트를 칸으로 먹었고, 스니펫 적용 상태가 늘 0 이었다.
    /// </summary>
    private const int TrFrameTailLength = 12;

    /// <summary>AI 펄스 줄: fprintf 4번(84 + 66 + 304 + 48).</summary>
    private const int AiPulseLength = 502;

    /// <summary>AI 세그먼트 줄: "%8d%16.7f%16.7f%16d%5s%16.7f%2d%8d".</summary>
    private const int AiSegmentLength = 87;

    /// <summary>TR 식별결과(tr_식별결과.cla)를 읽는다.</summary>
    public static TrClassificationResult? ReadTr(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var result = new TrClassificationResult();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read);

        ReadHeader(fs, result.Header);
        int segCount = ReadCount(fs);

        // 탐지 해역: "%20s%20s%16.7f"
        var area = ReadLine(fs, 20 + 20 + 16);
        result.Area.Latitude = Text(area, 0, 20);
        result.Area.Longitude = Text(area, 20, 20);
        result.Area.Distance = Double(Text(area, 40, 16));

        for (int i = 0; i < segCount; i++)
        {
            var seg = ParseTrSegment(ReadLine(fs, TrSegmentLength));
            // 프레임: 먼저 MFB 차수 "%2d", 그다음 프레임마다 MFB×"%9.4f" + "%2d%8d%2d"
            int mfbCount = Int(Cp949.GetString(ReadLine(fs, 2)));
            for (int j = 0; j < seg.FrameCount; j++)
                seg.Frames.Add(ParseTrFrame(ReadLine(fs, mfbCount * 9 + TrFrameTailLength), mfbCount));
            result.Segments.Add(seg);
        }
        return result;
    }

    /// <summary>AI 식별결과(ai_식별결과.cla)를 읽는다.</summary>
    public static AiClassificationResult? ReadAi(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        var result = new AiClassificationResult();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read);

        ReadHeader(fs, result.Header);
        int pulseCount = ReadCount(fs);

        for (int i = 0; i < pulseCount; i++)
        {
            var pulse = new AiPulseResult();
            ParseAiPulse(ReadLine(fs, AiPulseLength), pulse.Pulse);
            for (int j = 0; j < pulse.Pulse.Detail.SegmentCount; j++)
                pulse.Segments.Add(ParseAiSegment(ReadLine(fs, AiSegmentLength)));
            result.Pulses.Add(pulse);
        }
        return result;
    }

    /// <summary>한 줄(length 바이트)을 읽고 줄 끝을 건너뛴다.</summary>
    private static byte[] ReadLine(FileStream fs, int length)
    {
        var buf = ReadBlock(fs, length);
        SkipNewline(fs);
        return buf;
    }

    private static void ReadHeader(FileStream fs, ClassificationFileHeader h)
    {
        var b = ReadLine(fs, HeaderLength);
        h.RawAcousticDataFileName = Text(b, 0, 80);
        h.DetectSystem = Text(b, 80, 30);
        h.DetectShipName = Text(b, 110, 30);
        h.DetectSonar = Text(b, 140, 30);
        h.DetectDate = Text(b, 170, 20);
        h.AnalyzerId = Text(b, 190, 8);
        h.ClassificationEquipment = Text(b, 198, 8);
    }

    /// <summary>개수 줄 "%8d".</summary>
    private static int ReadCount(FileStream fs) => Int(Cp949.GetString(ReadLine(fs, 8)));

    private static TrSegmentResult ParseTrSegment(byte[] b) => new()
    {
        // "%8d%8d%20s%30s%8d%16.7f"
        EventId = Long(Text(b, 0, 8)),
        SegmentId = Long(Text(b, 8, 8)),
        Group = Text(b, 16, 20),
        TransientName = Text(b, 36, 30),
        FrameCount = Int(Text(b, 66, 8)),
        Score = Double(Text(b, 74, 16)),
        // "%80s%80s%2d%2d%8d%20s%2d"
        Comments = Text(b, 90, 80),
        AudioSnippetFileName = Text(b, 170, 80),
        AudioSnippetCount = Int(Text(b, 250, 2)),
        AppliedState = Byte(Text(b, 252, 2)),
        DbApplyId = Int(Text(b, 254, 8)),
        DbAppliedDate = Text(b, 262, 20),
        SnippetAppliedState = Byte(Text(b, 282, 2)),
    };

    private static TrFrameResult ParseTrFrame(byte[] b, int mfbCount)
    {
        var line = Cp949.GetString(b);
        var fr = new TrFrameResult();
        for (int k = 0; k < mfbCount; k++)
            fr.Mfb.Add(Double(line.Substring(k * 9, 9)));
        fr.AppliedState = Byte(line.Substring(mfbCount * 9, 2));
        fr.DbApplyId = Int(line.Substring(mfbCount * 9 + 2, 8));
        fr.SnippetAppliedState = Byte(line.Substring(mfbCount * 9 + 10, 2));
        return fr;
    }

    private static void ParseAiPulse(byte[] b, AiPulseInfo p)
    {
        // "%8d%30s%30s%16.7f"
        p.Detail.PulseId = Long(Text(b, 0, 8));
        p.SonarName = Text(b, 8, 30);
        p.PulseName = Text(b, 38, 30);
        p.Score = Double(Text(b, 68, 16));
        // "%16d%16d%10s%12.3f%12s"
        p.Detail.PulseLength = Long(Text(b, 84, 16));
        p.Detail.Pri = Long(Text(b, 100, 16));
        p.Detail.TrmMode = Text(b, 116, 10);
        p.Detail.Spl = Double(Text(b, 126, 12));
        p.Detail.PulseModulation = Text(b, 138, 12);
        // "%80s%80s%80s%20s%20s%16.7f%8d"
        p.GramSnippetFileName = Text(b, 150, 80);
        p.AudioSnippetFileName = Text(b, 230, 80);
        p.Comment = Text(b, 310, 80);
        p.Latitude = Text(b, 390, 20);
        p.Longitude = Text(b, 410, 20);
        p.Distance = Double(Text(b, 430, 16));
        p.Detail.SegmentCount = Int(Text(b, 446, 8));
        // "%8d%8d%2d%8d%20s%2d"
        p.GramSnippetCount = Int(Text(b, 454, 8));
        p.AudioSnippetCount = Int(Text(b, 462, 8));
        p.AppliedState = Byte(Text(b, 470, 2));
        p.DbApplyId = Int(Text(b, 472, 8));
        p.DbAppliedDate = Text(b, 480, 20);
        p.SnippetAppliedState = Byte(Text(b, 500, 2));
    }

    private static AiSegmentResult ParseAiSegment(byte[] b) => new()
    {
        SegmentId = Int(Text(b, 0, 8)),
        StartFreq = Double(Text(b, 8, 16)),
        EndFreq = Double(Text(b, 24, 16)),
        SegmentLength = Long(Text(b, 40, 16)),
        Modulation = Text(b, 56, 5),
        Score = Double(Text(b, 61, 16)),
        AppliedState = Byte(Text(b, 77, 2)),
        DbApplyId = Int(Text(b, 79, 8)),
    };
}
