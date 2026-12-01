namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

// [찾기:DB선택] [찾기:타겟판정]
/// <summary>
/// NAIMS2 스키마지만 <b>이관 타겟으로 쓰면 안 되는 DB</b> 한 건 (JSON foreignTargetDatabases[]).
/// 표 모양으로는 우리 시험 DB 와 구별되지 않으므로 이름과 사유를 규칙 파일에 적어 둔다.
/// </summary>
public sealed class RuleForeignTarget
{
    /// <summary>DB 이름(대소문자 무시).</summary>
    public string Name { get; set; } = "";
    /// <summary>막는 사유 — 화면·점검 로그에 그대로 보인다.</summary>
    public string Reason { get; set; } = "";
}
