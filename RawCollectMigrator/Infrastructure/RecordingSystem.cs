namespace RawCollectMigrator.Infrastructure;

/// <summary>
/// RECORDING_SYSTEM(PREC_SRC_SIG, varchar(30)) 어휘를 한 벌로 통일한다.
///
/// 같은 체계를 .alg 는 "ISUS83"·"USNAVY" 로, DMF 는 "ISUS83-TCIS"·"US Navy" 로 적는다
/// (DMF 어휘의 정의는 레거시 USPASK_APU\DataManage\DataManageDefine.h:180 DMTEXT_DETPLATFORM_*).
/// 두 출처가 섞여 들어오므로 컬럼에는 한 가지 표기만 남도록 여기서 정규화한다.
/// 표기는 기존에 이관된 값을 흔들지 않도록 .alg 매핑이 내던 형태를 정본으로 삼는다.
/// </summary>
public static class RecordingSystem
{
    /// <summary>
    /// .alg szDetVesselClass 또는 DMF [LIST]수집체계 원문을 정본 표기로 바꾼다.
    /// 알 수 없는 값·빈 값은 "ETC".
    /// </summary>
    /// <param name="raw">원문(대소문자·공백 무관).</param>
    /// <returns>정본 RECORDING_SYSTEM 문자열.</returns>
    public static string Normalize(string? raw)
    {
        var s = (raw ?? "").Trim().ToUpperInvariant().Replace(" ", "").Replace("_", "-");
        return s switch
        {
            "ISUS83-TCIS" or "ISUS83TCIS" or "ISUSTCIS" or "ISUS83" => "ISUS83-TCIS",
            "ISUS90"                                                => "ISUS90",
            "JANGBOGO3" or "JANG3"                                  => "JANGBOGO3",
            "FTAS-TCIS" or "FTASTCIS"                               => "FTAS-TCIS",
            "WSD-210K" or "WSD210K"                                 => "WSD-210K",
            "SQR-230K" or "SQR230K"                                 => "SQR-230K",
            "SQR-220K" or "SQR220K"                                 => "SQR-220K",
            "TSM2932S"                                              => "TSM2932S",
            "FAMS"                                                  => "FAMS",
            "P-3C" or "P3C"                                         => "P-3C",
            "ADD" or "ADD-TEC" or "ADDTEC"                          => "ADD",
            "US" or "USNAVY" or "US-NAVY"                           => "US-NAVY",
            _                                                       => "ETC",
        };
    }

    /// <summary>정규화 결과가 실제 체계로 식별됐는지(= ETC 로 떨어지지 않았는지).</summary>
    /// <param name="raw">원문.</param>
    /// <returns>ETC 가 아니면 true.</returns>
    public static bool IsIdentified(string? raw) => Normalize(raw) != "ETC";
}
