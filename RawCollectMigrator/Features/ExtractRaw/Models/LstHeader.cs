namespace RawCollectMigrator.Features.ExtractRaw.Models;

/// <summary>
/// 리스트 파일(.lst) 헤더 모델. 원음자료 1건의 메타데이터(탐지 체계/함명/일자 등)를 표현.
/// 레거시 LST 헤더 블록에 대응하며, 요약 표시용으로 사용.
/// </summary>
public sealed class LstHeader
{
    /// <summary>원음(원 음향자료) 파일명.</summary>
    public string RawAcousticDataFileName { get; set; } = "";
    /// <summary>탐지 체계명.</summary>
    public string DetectSystem { get; set; } = "";
    /// <summary>탐지 함명.</summary>
    public string DetectShipName { get; set; } = "";
    /// <summary>탐지 소나명.</summary>
    public string DetectSonar { get; set; } = "";
    /// <summary>탐지 일자.</summary>
    public string DetectDate { get; set; } = "";
    /// <summary>분석자 ID.</summary>
    public string AnalyzerID { get; set; } = "";
    /// <summary>분류(식별) 장비명.</summary>
    public string ClassificationEquipment { get; set; } = "";

    /// <summary>헤더 항목을 여러 줄로 정리한 요약 표시 문자열.</summary>
    public string Summary =>
        $"원음자료명 : {RawAcousticDataFileName}\n" +
        $"탐지체계   : {DetectSystem}\n" +
        $"탐지함명   : {DetectShipName}\n" +
        $"탐지소나   : {DetectSonar}\n" +
        $"탐지일자   : {DetectDate}\n" +
        $"분석자ID   : {AnalyzerID}\n" +
        $"분류장비   : {ClassificationEquipment}";
}
