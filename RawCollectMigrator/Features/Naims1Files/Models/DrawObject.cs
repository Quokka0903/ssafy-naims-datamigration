namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>그램 위 커서 · 도형 하나. C++ CDrawObject(GramBase.h) — 파일에는 구조체가 통째로 6,204바이트씩 기록된다.</summary>
public sealed class DrawObject
{
    /// <summary>C++ m_uiObjectID</summary>
    public uint ObjectId { get; set; }
    /// <summary>C++ m_uiCursorType</summary>
    public uint CursorType { get; set; }
    public DrawPoint StartPoint { get; set; }
    public DrawPoint EndPoint { get; set; }
    /// <summary>C++ strText[100] (CP949)</summary>
    public string Text { get; set; } = "";
    /// <summary>C++ m_CurRect</summary>
    public DrawRect CurrentRect { get; set; }
    public float FundamentalFreq { get; set; }
    public float StartFreq { get; set; }
    public int YPos { get; set; }
    /// <summary>눈금 300개. C++ m_Tick[300]</summary>
    public IReadOnlyList<DrawPoint> Ticks { get; init; } = Array.Empty<DrawPoint>();
    /// <summary>눈금 시작점 300개. C++ m_TickStartPoint[300]</summary>
    public IReadOnlyList<DrawPoint> TickStartPoints { get; init; } = Array.Empty<DrawPoint>();
    /// <summary>선택 표시 300개. C++ m_Select[300]</summary>
    public IReadOnlyList<int> Selected { get; init; } = Array.Empty<int>();
    /// <summary>C++ COLORREF m_Color</summary>
    public uint Color { get; set; }
    /// <summary>레이시오 커서 개수. C++ m_nRatioNum</summary>
    public int RatioCount { get; set; }
    /// <summary>레이시오 커서 마크 10개. C++ char m_arrStrCursorMark[10][4]</summary>
    public IReadOnlyList<string> CursorMarks { get; init; } = Array.Empty<string>();
    /// <summary>C++ BOOL m_Set</summary>
    public bool IsSet { get; set; }
}
