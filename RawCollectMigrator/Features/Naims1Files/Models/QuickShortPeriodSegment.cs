namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>Quick 단주기 목록 파일의 세그먼트 레코드(64바이트, 리틀엔디언).</summary>
public sealed record QuickShortPeriodSegment(
    uint SegmentId, long StartTime, long EndTime, long Length, float LdaX, float LdaY,
    uint DetectingType, uint FrameCount, float StartFreq, float EndFreq, int Modulation, float CenterFreq, float BandWidth)
{
    /// <summary>레코드 크기(바이트).</summary>
    public const int ByteSize = 64;
}
