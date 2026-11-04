namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>TR 세그먼트의 프레임 하나 — MFB 값과 DB · 스니펫 적용 상태.</summary>
public sealed class TrFrameResult
{
    /// <summary>MFB 값. C++ arrMFB</summary>
    public List<double> Mfb { get; } = new();
    /// <summary>DB 적용 상태</summary>
    public byte AppliedState { get; set; }
    /// <summary>DB 적용 ID</summary>
    public int DbApplyId { get; set; }
    /// <summary>스니펫 적용 상태(C++ byteSnippetAppliedSate)</summary>
    public byte SnippetAppliedState { get; set; }
}
