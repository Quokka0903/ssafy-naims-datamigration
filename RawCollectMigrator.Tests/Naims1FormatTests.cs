using System.Globalization;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;
using RawCollectMigrator.Features.Naims1Files.Parsers;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// NAIMS1 파일 판독기를 C++ 쓰는 쪽 레이아웃대로 만든 합성 파일로 확인한다
/// (근거: APU FileReadWriteFunc.cpp · TRScoring.h · AIScoring.h · GramBase.h).
/// </summary>
public sealed class Naims1FormatTests : IDisposable
{
    private static readonly Encoding Cp949;
    private static readonly double[] FirstFrameMfb = { 1.5, 2.5, 3.5 };
    private static readonly double[] SecondFrameMfb = { 4.5, 5.5, 6.5 };
    private static readonly string[] ExpectedCursorMarks = { "R0", "R1", "", "", "", "", "", "", "", "" };
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "n1fmt_" + Guid.NewGuid().ToString("N"));

    static Naims1FormatTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Cp949 = Encoding.GetEncoding(949);
    }

    public Naims1FormatTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 정리 실패는 무시 */ }
    }

    // ── printf 흉내 ──
    private static string S(string v, int w) => v.PadLeft(w);
    private static string D(long v, int w) => v.ToString(CultureInfo.InvariantCulture).PadLeft(w);
    private static string F(double v, int w, int p = 7) => v.ToString("F" + p, CultureInfo.InvariantCulture).PadLeft(w);
    private static string Header206() =>
        S("RAW.wav", 80) + S("SYS", 30) + S("SHIP", 30) + S("SONAR", 30) + S("20201202", 20) + S("op1", 8) + S("APU1", 8);

    private string WriteText(string name, params string[] lines)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, Cp949.GetBytes(string.Join("", lines.Select(l => l + "\r\n"))));
        return p;
    }

    private string WriteBytes(string name, Action<BinaryWriter> write)
    {
        var p = Path.Combine(_dir, name);
        using (var bw = new BinaryWriter(File.Create(p), Cp949)) write(bw);
        return p;
    }

    private static void Fixed(BinaryWriter bw, string s, int n)
    {
        var b = new byte[n];
        var src = Cp949.GetBytes(s);
        Array.Copy(src, b, Math.Min(src.Length, n));
        bw.Write(b);
    }

    [Fact]
    public void TrCla_ReadsFramesWithEightDigitDbApplyId()
    {
        // 세그먼트 1개, MFB 차수 3, 프레임 2개. 프레임 끝 "%2d%8d%2d" — DB적용ID 는 8칸이다.
        var seg = D(7, 8) + D(70, 8) + S("GRP", 20) + S("과도신호", 30 - 4) + D(2, 8) + F(0.5, 16)
                + S("설명", 80 - 2) + S("snip.wav", 80) + D(1, 2) + D(1, 2) + D(12345678, 8) + S("2020-12-02", 20) + D(1, 2);
        var path = WriteText("tr.cla",
            Header206(), D(1, 8), S("36:24:54 N", 20) + S("130:39:48 E", 20) + F(12.5, 16), seg, D(3, 2),
            F(1.5, 9, 4) + F(2.5, 9, 4) + F(3.5, 9, 4) + D(1, 2) + D(87654321, 8) + D(1, 2),
            F(4.5, 9, 4) + F(5.5, 9, 4) + F(6.5, 9, 4) + D(0, 2) + D(11, 8) + D(0, 2));

        var r = ClaFileReader.ReadTr(path)!;

        Assert.Equal("RAW.wav", r.Header.RawAcousticDataFileName);
        Assert.Equal("36:24:54 N", r.Area.Latitude);
        Assert.Equal(12.5, r.Area.Distance);
        var s = Assert.Single(r.Segments);
        Assert.Equal((7L, 70L, 2), (s.EventId, s.SegmentId, s.FrameCount));
        Assert.Equal("과도신호", s.TransientName);
        Assert.Equal(12345678, s.DbApplyId);
        Assert.Equal(2, s.Frames.Count);
        Assert.Equal(FirstFrameMfb, s.Frames[0].Mfb);
        Assert.Equal((byte)1, s.Frames[0].AppliedState);
        Assert.Equal(87654321, s.Frames[0].DbApplyId);
        Assert.Equal((byte)1, s.Frames[0].SnippetAppliedState);   // N1toN2 판은 늘 0 이었다
        Assert.Equal(SecondFrameMfb, s.Frames[1].Mfb);
        Assert.Equal(11, s.Frames[1].DbApplyId);
    }

    [Fact]
    public void AiCla_ReadsPulseAndSegments()
    {
        var pulse = D(5, 8) + S("SONAR-A", 30) + S("PULSE-B", 30) + F(0.75, 16)
                  + D(1200, 16) + D(3000, 16) + S("CW", 10) + F(180.5, 12, 3) + S("LFM", 12)
                  + S("g.grm", 80) + S("a.wav", 80) + S("c", 80) + S("lat", 20) + S("lon", 20) + F(3.0, 16) + D(2, 8)
                  + D(1, 8) + D(1, 8) + D(1, 2) + D(99, 8) + S("2020", 20) + D(1, 2);
        string Seg(int id) => D(id, 8) + F(100, 16) + F(200, 16) + D(50, 16) + S("FM", 5) + F(0.9, 16) + D(1, 2) + D(id * 10, 8);
        var path = WriteText("ai.cla", Header206(), D(1, 8), pulse, Seg(1), Seg(2));

        var r = ClaFileReader.ReadAi(path)!;

        var p = Assert.Single(r.Pulses);
        Assert.Equal(5, p.Pulse.Detail.PulseId);
        Assert.Equal("SONAR-A", p.Pulse.SonarName);
        Assert.Equal(180.5, p.Pulse.Detail.Spl);
        Assert.Equal(99, p.Pulse.DbApplyId);
        Assert.Equal(2, p.Segments.Count);
        Assert.Equal((2, 20, "FM"), (p.Segments[1].SegmentId, p.Segments[1].DbApplyId, p.Segments[1].Modulation));
    }

    [Fact]
    public void Cla_MissingFile_ReturnsNull()
    {
        Assert.Null(ClaFileReader.ReadTr(Path.Combine(_dir, "none.cla")));
        Assert.Null(ClaFileReader.ReadAi(Path.Combine(_dir, "none.cla")));
    }

    [Fact]
    public void NbFea_RecordIs891Bytes_GramAppliedStateRead()
    {
        // "%8d%16d%16d%16.7f×5" + "%6s%10d%2d%240s%20s%20s%2s%16.7f" + "%3s%8d%240s%80s%80s" + "%16.7f%16.7f%2d%8d%2d"
        string Rec(int n) => D(n, 8) + D(10, 16) + D(20, 16) + F(1, 16) + F(2, 16) + F(1.5, 16) + F(0.5, 16) + F(0.1, 16)
            + S("Y", 6) + D(3, 10) + D(1, 2) + S("1", 240) + S("SRC", 20) + S("SRC2", 20) + S("L", 2) + F(140, 16)
            + S("N", 3) + D(1, 8) + S("cmt", 240) + S("g.grm", 80) + S("a.wav", 80)
            + F(12, 16) + F(0.8, 16) + D(1, 2) + D(4321, 8) + D(1, 2);
        Assert.Equal(891, Rec(1).Length);
        var header = S("RAW.wav", 80) + S("SYS", 30) + S("SHIP", 30) + S("SNR", 10) + S("20201202", 20) + S("op", 8) + S("APU1", 8);
        var path = WriteText("nb.fea", header, D(2, 8), Rec(1), Rec(2));

        var info = NbResultReader.ReadFeatures(path);

        Assert.Equal(2, info.Count);
        Assert.Equal("SNR", info.Header.DetectSonar);
        Assert.Equal(2, info.Features[1].FeatureNumber);
        Assert.Equal(4321, info.Features[0].DbApplyId);
        Assert.Equal((byte)1, info.Features[0].GramAppliedState);   // N1toN2 판은 늘 0 이었다
        Assert.Equal("a.wav", info.Features[1].AudioFileName);
    }

    [Fact]
    public void TrTmp_PicksConfirmedItem()
    {
        var path = WriteBytes("tr.tmp", bw =>
        {
            bw.Write(1);                         // 이벤트 수
            bw.Write(11); bw.Write(1); bw.Write(3);   // EventID · ConfirmedCount · SegmentCount
            // TR_SEGMENT_RESULT(636)
            bw.Write(21); bw.Write(8); bw.Write(2);   // id · itemCount · confirmedItem(2번 후보)
            Fixed(bw, "SRC", 31); bw.Write((byte)4); Fixed(bw, "코멘트", 81); bw.Write(new byte[3]);
            bw.Write(0.25f); Fixed(bw, "snip.wav", 81); bw.Write(new byte[3]); bw.Write(1);
            for (int k = 0; k < 8; k++)
            {
                bw.Write(100 + k); Fixed(bw, "ITEM" + k, 30); bw.Write((byte)k); bw.Write((byte)0);
                bw.Write(k * 0.1f); bw.Write(0.5f); bw.Write(k + 1); bw.Write(k == 1 ? 1 : 0);
            }
        });
        Assert.Equal(4 + 12 + 636, new FileInfo(path).Length);

        var ev = Assert.Single(TmpFileReader.ReadTr(path));

        var seg = Assert.Single(ev.Segments);
        Assert.Equal((21, 2, "SRC", "코멘트", "snip.wav", true), (seg.SegmentId, seg.ConfirmedItem, seg.SourceName, seg.Comment, seg.AudioSnippetFileName, seg.IsMergedCls));
        Assert.Equal("ITEM1", seg.ConfirmedResultItem!.SourceName);
        Assert.True(seg.ConfirmedResultItem.IsConfirmed);
        Assert.Equal(101, seg.ConfirmedResultItem.DbTrSegId);
    }

    private static void WriteAiEvent(BinaryWriter bw, int id, int mode, int segs, bool cutInSecondSegment = false)
    {
        bw.Write(id); Fixed(bw, "SONAR", 31); Fixed(bw, "PULSE", 31); Fixed(bw, "cmt", 81);
        bw.Write(0.9f); bw.Write(mode); bw.Write(500 + id);
        if (mode is not (1 or 2)) return;
        bw.Write(700 + id); Fixed(bw, "PULSE", 31); Fixed(bw, "SONAR", 31); bw.Write(0.8); bw.Write(1); bw.Write(segs); bw.Write(1);
        bw.Write(segs);
        for (int j = 0; j < segs; j++)
        {
            bw.Write(900 + j); bw.Write(j); bw.Write(j + 1);
            if (cutInSecondSegment && j == 1) return;   // 여기서 파일이 끊긴다
            bw.Write(0); bw.Write(0.5 + j);              // 정렬 채움 4 + double
        }
    }

    [Fact]
    public void AiTmp_ReadsCandidateAndSegmentsWithPadding()
    {
        var path = WriteBytes("ai.tmp", bw =>
        {
            bw.Write(2);
            WriteAiEvent(bw, 1, mode: 1, segs: 2);
            WriteAiEvent(bw, 2, mode: 3, segs: 0);   // 식별 불가 — 후보 없음
        });

        var list = TmpFileReader.ReadAi(path);

        Assert.Equal(2, list.Count);
        var cand = Assert.Single(list[0].Candidates);
        Assert.Equal(701, cand.DbPulseId);
        Assert.Equal(2, cand.Segments.Count);
        Assert.Equal((901, 1, 2, 1.5), (cand.Segments[1].DbSegmentId, cand.Segments[1].SegmentId, cand.Segments[1].Rank, cand.Segments[1].Score));
        Assert.Empty(list[1].Candidates);
    }

    [Fact]
    public void AiTmp_TruncatedSegment_KeepsEventWithSegmentsReadSoFar()
    {
        var path = WriteBytes("ai_cut.tmp", bw =>
        {
            bw.Write(1);
            WriteAiEvent(bw, 1, mode: 2, segs: 2, cutInSecondSegment: true);
        });

        var ev = Assert.Single(TmpFileReader.ReadAi(path));
        Assert.Single(ev.Candidates[0].Segments);
    }

    [Fact]
    public void AiTmp_TruncatedCandidate_DropsEvent()
    {
        var path = WriteBytes("ai_cut2.tmp", bw =>
        {
            bw.Write(1);
            bw.Write(1); Fixed(bw, "S", 31); Fixed(bw, "P", 31); Fixed(bw, "c", 81); bw.Write(0.9f); bw.Write(1); bw.Write(5);
            bw.Write(7);   // 후보 DBPulseID 까지만
        });
        Assert.Empty(TmpFileReader.ReadAi(path));
    }

    [Fact]
    public void DrawingList_ReadsCppLayout6204Bytes()
    {
        var path = WriteBytes("drawinglist", bw =>
        {
            for (int n = 0; n < 2; n++)
            {
                bw.Write((uint)(n + 1)); bw.Write(3u); bw.Write(10); bw.Write(20); bw.Write(30); bw.Write(40);
                Fixed(bw, "커서" + n, 100);
                bw.Write(1); bw.Write(2); bw.Write(3); bw.Write(4);
                bw.Write(50.5f); bw.Write(10.25f); bw.Write(7);
                for (int i = 0; i < 600; i++) { bw.Write(i); bw.Write(-i); }   // Tick · TickStart
                for (int i = 0; i < 300; i++) bw.Write(i % 2);
                bw.Write(0x00FF00u); bw.Write(2);
                for (int i = 0; i < 10; i++) Fixed(bw, i < 2 ? "R" + i : "", 4);
                bw.Write(1);
            }
            bw.Write(new byte[100]);   // 끝의 모자란 조각은 버린다
        });
        Assert.Equal(2 * DrawingListReader.ObjectSize + 100, new FileInfo(path).Length);

        var list = DrawingListReader.Read(path);

        Assert.Equal(2, list.Count);
        var o = list[1];
        Assert.Equal((2u, 3u, "커서1"), (o.ObjectId, o.CursorType, o.Text));
        Assert.Equal(new DrawPoint(10, 20), o.StartPoint);
        Assert.Equal(new DrawRect(1, 2, 3, 4), o.CurrentRect);
        Assert.Equal((50.5f, 7), (o.FundamentalFreq, o.YPos));
        Assert.Equal(new DrawPoint(299, -299), o.Ticks[299]);
        Assert.Equal(new DrawPoint(300, -300), o.TickStartPoints[0]);
        Assert.Equal(1, o.Selected[1]);
        Assert.Equal((0x00FF00u, 2), (o.Color, o.RatioCount));
        Assert.Equal(ExpectedCursorMarks, o.CursorMarks);
        Assert.True(o.IsSet);
    }

    [Fact]
    public void NbList_ParsesNulAndSpaceSeparatedLines()
    {
        var path = Path.Combine(_dir, "NBlist.txt");
        var nul = string.Join("\0", "협대역", "a", "b", "4000", "c", "d", "e", "100") + "\0";
        var lines = nul + "\r\n" + "BT x y 800 z w v 5\r\n" + "짧은 줄\r\n" + "AN 1 2 0 3 4 5 6\r\n";
        File.WriteAllBytes(path, Cp949.GetBytes(lines));

        var rows = NbListReader.Read(path, Cp949);

        Assert.Equal(2, rows.Count);   // 짧은 줄 · 크기 0 줄은 건너뛴다
        Assert.Equal(("협대역", 1, 100, 1100, 4000), (rows[0].TypeText, rows[0].TypeCode, rows[0].StartFrame, rows[0].EndFrame, rows[0].ExtractSizeBytes));
        Assert.Equal(("BT", 3, 5, 205), (rows[1].TypeText, rows[1].TypeCode, rows[1].StartFrame, rows[1].EndFrame));
    }

    [Fact]
    public void QuickShortPeriodList_ReadsEventAndSegments()
    {
        var path = WriteBytes("quick.lst", bw =>
        {
            bw.Write(9); bw.Write(100L); bw.Write(200L); bw.Write(100L); bw.Write(2u); bw.Write(1);
            bw.Write(1); bw.Write(0); bw.Write(0); bw.Write(1u);
            Fixed(bw, @"D:\SD\폴더", 255);
            bw.Write(3u); bw.Write(110L); bw.Write(150L); bw.Write(40L); bw.Write(0.1f); bw.Write(0.2f);
            bw.Write(2u); bw.Write(5u); bw.Write(1000f); bw.Write(2000f); bw.Write(1); bw.Write(1500f); bw.Write(1000f);
        });
        Assert.Equal(QuickShortPeriodEvent.ByteSize + QuickShortPeriodSegment.ByteSize, new FileInfo(path).Length);

        var (ev, segs) = Assert.Single(QuickShortPeriodListReader.ReadAll(path, Cp949));

        Assert.Equal((9, 1, @"D:\SD\폴더"), (ev.EventId, ev.SegmentCount, ev.DirPathText));
        var s = Assert.Single(segs);
        Assert.Equal((3u, 150L, 5u, 1500f), (s.SegmentId, s.EndTime, s.FrameCount, s.CenterFreq));
    }
}
