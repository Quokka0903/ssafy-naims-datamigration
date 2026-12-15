namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

/// <summary>
/// 신규 DB 에서 <b>삭제된</b> 타겟 표 한 건 (JSON retiredTargetTables[]).
/// 이관 계획에는 남아 있지만 개발 DB(NAIMS2) 에 더는 없는 표다. 타겟에 그 표가 <b>실제로 없을 때만</b> 건너뛰고,
/// 있으면(옛 세대 DB) 종전대로 이관한다. 목록에 없는 표가 타겟에 없으면 여전히 표 전체 실패(TableFailed)로 커밋을 막는다.
/// </summary>
public sealed class RuleRetiredTarget
{
    /// <summary>타겟 표 이름(대소문자 무시).</summary>
    public string Name { get; set; } = "";
    /// <summary>삭제 근거 — 로그에 그대로 보인다.</summary>
    public string Reason { get; set; } = "";
}
