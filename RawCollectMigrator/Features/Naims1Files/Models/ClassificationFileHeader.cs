namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>식별결과 파일(.cla · .fea) 첫 줄 — 원음 · 탐지 체계 · 분석자. C++ CLASSIFICATION_HEADER.</summary>
public sealed class ClassificationFileHeader
{
    /// <summary>원음 자료명</summary>
    public string RawAcousticDataFileName { get; set; } = "";
    /// <summary>탐지 체계(대체 탐지 함 이름)</summary>
    public string DetectSystem { get; set; } = "";
    /// <summary>탐지 함 이름</summary>
    public string DetectShipName { get; set; } = "";
    /// <summary>탐지 소나</summary>
    public string DetectSonar { get; set; } = "";
    /// <summary>탐지 일자</summary>
    public string DetectDate { get; set; } = "";
    /// <summary>분석자 ID</summary>
    public string AnalyzerId { get; set; } = "";
    /// <summary>분류 장비</summary>
    public string ClassificationEquipment { get; set; } = "";
}
