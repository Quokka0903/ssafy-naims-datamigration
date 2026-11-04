namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>Quick 단주기 목록 파일의 이벤트 레코드(307바이트, 리틀엔디언). 뒤에 세그먼트 SegmentCount 개가 따른다.</summary>
/// <param name="DirPathRaw">디렉터리 경로 원본 255바이트.</param>
/// <param name="DirPathText">경로를 지정한 인코딩으로 푼 것(인코딩을 주지 않았거나 비었으면 null).</param>
public sealed record QuickShortPeriodEvent(
    int EventId, long StartTime, long EndTime, long EventLength, uint DetectingType, int SegmentCount,
    int AiSegmentCount, int TrSegmentCount, int UnknownSegmentCount, uint ManualOrAuto,
    IReadOnlyList<byte> DirPathRaw, string? DirPathText)
{
    /// <summary>레코드 크기(바이트).</summary>
    public const int ByteSize = 307;
}
