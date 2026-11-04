using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 그램 커서 · 도형 목록(drawinglist) 판독. C++ 는 CDrawObject 를 구조체째로
/// <c>ff.Write(pObj, sizeof(CDrawObject))</c> 했다(QuickLeftDigitalSaveView.cpp) — 객체당 6,204바이트.
///
/// 레이아웃(GramBase.h, 가상 함수 없음 · 모두 4바이트 정렬):
/// UINT ObjectID · UINT CursorType · CPoint Start · CPoint End · char strText[100] · CRect CurRect ·
/// float FundamentalFreq · float StartFreq · int YPos · CPoint Tick[300] · CPoint TickStart[300] ·
/// int Select[300] · COLORREF Color · int RatioNum · char CursorMark[10][4] · BOOL Set.
///
/// ※ N1toN2 판은 Marshal 로 읽으면서 CursorMark 를 string[](포인터 10개)로 잡아 C++ 의 char[10][4] 와 어긋났다.
///   여기서는 위 레이아웃대로 칸마다 직접 읽는다.
/// </summary>
public static class DrawingListReader
{
    /// <summary>sizeof(CDrawObject).</summary>
    public const int ObjectSize = 6204;

    private const int TextLength = 100;
    private const int TickCount = 300;
    private const int CursorMarkCount = 10;
    private const int CursorMarkLength = 4;

    /// <summary>파일 전체를 읽는다(파일 길이 / 6,204 개). 끝의 모자란 조각은 버린다.</summary>
    public static List<DrawObject> Read(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read);
        using var br = new BinaryReader(fs);
        long count = fs.Length / ObjectSize;
        var list = new List<DrawObject>((int)Math.Min(count, int.MaxValue));
        for (long i = 0; i < count; i++)
            list.Add(ReadObject(br));
        return list;
    }

    /// <summary>객체 하나(6,204바이트)를 읽는다.</summary>
    public static DrawObject ReadObject(BinaryReader br)
    {
        var enc = FixedWidthText.Cp949;
        var o = new DrawObject
        {
            ObjectId = br.ReadUInt32(),
            CursorType = br.ReadUInt32(),
            StartPoint = ReadPoint(br),
            EndPoint = ReadPoint(br),
            Text = CString(enc, br.ReadBytes(TextLength)),
            CurrentRect = new DrawRect(br.ReadInt32(), br.ReadInt32(), br.ReadInt32(), br.ReadInt32()),
            FundamentalFreq = br.ReadSingle(),
            StartFreq = br.ReadSingle(),
            YPos = br.ReadInt32(),
            Ticks = ReadPoints(br, TickCount),
            TickStartPoints = ReadPoints(br, TickCount),
            Selected = ReadInts(br, TickCount),
            Color = br.ReadUInt32(),
            RatioCount = br.ReadInt32(),
            CursorMarks = ReadCursorMarks(br, enc),
            IsSet = br.ReadInt32() != 0,
        };
        return o;
    }

    private static DrawPoint ReadPoint(BinaryReader br) => new(br.ReadInt32(), br.ReadInt32());

    private static DrawPoint[] ReadPoints(BinaryReader br, int n)
    {
        var a = new DrawPoint[n];
        for (int i = 0; i < n; i++) a[i] = ReadPoint(br);
        return a;
    }

    private static int[] ReadInts(BinaryReader br, int n)
    {
        var a = new int[n];
        for (int i = 0; i < n; i++) a[i] = br.ReadInt32();
        return a;
    }

    private static string[] ReadCursorMarks(BinaryReader br, Encoding enc)
    {
        var a = new string[CursorMarkCount];
        for (int i = 0; i < CursorMarkCount; i++) a[i] = CString(enc, br.ReadBytes(CursorMarkLength));
        return a;
    }

    /// <summary>C 문자열(NUL 앞까지).</summary>
    private static string CString(Encoding enc, byte[] b)
    {
        int nul = Array.IndexOf(b, (byte)0);
        return enc.GetString(b, 0, nul >= 0 ? nul : b.Length);
    }
}
