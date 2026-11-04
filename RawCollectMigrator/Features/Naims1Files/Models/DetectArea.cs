namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>탐지 해역(위도 · 경도 · 거리).</summary>
public sealed class DetectArea
{
    /// <summary>탐지 해역 위도(원문). C++ strDetectionSeaAreaLatitude</summary>
    public string Latitude { get; set; } = "";
    /// <summary>탐지 해역 경도(원문). C++ strDetectionSeaAreaLongitude</summary>
    public string Longitude { get; set; } = "";
    /// <summary>거리. C++ fDistance</summary>
    public double Distance { get; set; }
}
