namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 식별결과(.cla) 세그먼트 하나.</summary>
public sealed class TrSegmentResult
{
    public long EventId { get; set; }
    public long SegmentId { get; set; }
    public string Group { get; set; } = "";
    /// <summary>과도신호 이름</summary>
    public string TransientName { get; set; } = "";
    /// <summary>프레임 수(C++ nFrameNum)</summary>
    public int FrameCount { get; set; }
    public double Score { get; set; }
    public string Comments { get; set; } = "";
    public string AudioSnippetFileName { get; set; } = "";
    /// <summary>C++ nAudioSnippetNum</summary>
    public int AudioSnippetCount { get; set; }
    public byte AppliedState { get; set; }
    public int DbApplyId { get; set; }
    public string DbAppliedDate { get; set; } = "";
    public byte SnippetAppliedState { get; set; }
    /// <summary>프레임 결과.</summary>
    public List<TrFrameResult> Frames { get; } = new();
}
