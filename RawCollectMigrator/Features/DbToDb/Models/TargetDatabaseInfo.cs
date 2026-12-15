namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>타겟 후보 DB 의 판정.</summary>
public enum TargetDatabaseKind
{
    /// <summary>master·msdb·model·tempdb — 어떤 경우에도 타겟이 아니다.</summary>
    System,
    /// <summary>NAIMS2 표(세대 프로브 표)가 하나도 없다.</summary>
    NotNaims2,
    /// <summary>NAIMS2 스키마지만 남의 DB(mapping_rules.json foreignTargetDatabases) — 타겟 금지.</summary>
    Foreign,
    /// <summary>NAIMS2 · 261103 종합묶음 1~7 적용(신세대).</summary>
    Final1,
    /// <summary>NAIMS2 · 묶음 미적용(구세대).</summary>
    Legacy0,
    /// <summary>NAIMS2 · 묶음이 일부만 적용(세대 섞임) — 이관기는 중단한다.</summary>
    Mixed,
    /// <summary>목록에는 보이지만 카탈로그를 읽지 못했다(권한·시간 초과·복원 중 등) — NAIMS2 인지 알 수 없다.</summary>
    Unreadable,
}

// [찾기:타겟판정] [찾기:DB선택]
/// <summary>
/// 한 서버 안의 DB 한 개에 대한 타겟 판정. 판정 규칙은 <see cref="Classify"/> 한 곳이다 —
/// 연결 탐색 창의 DB 목록과 이관 직전 세대 실측(<c>TargetProfile.ProbeAsync</c>)이 같은 규칙을 쓴다.
/// </summary>
public sealed record TargetDatabaseInfo(
    string Name,
    TargetDatabaseKind Kind,
    int ProbeTablesPresent,
    int ProbeColumnsPresent,
    int ProbeCount,
    int UserTableCount,
    string? Detail = null)
{
    /// <summary>이관 타겟으로 고를 수 있는가(시스템 DB·NAIMS2 아님·세대 섞임은 불가).</summary>
    public bool CanUseAsTarget => Kind is TargetDatabaseKind.Final1 or TargetDatabaseKind.Legacy0;

    /// <summary>목록에 보일 판정 문구.</summary>
    public string Verdict => Kind switch
    {
        TargetDatabaseKind.Unreadable => "읽지 못함 — 타겟 불가: " + (Detail ?? "원인 미상"),
        TargetDatabaseKind.System => "시스템 DB — 타겟 불가",
        TargetDatabaseKind.NotNaims2 => "NAIMS2 아님 — 타겟 불가",
        TargetDatabaseKind.Foreign => "다른 용도 DB — 타겟 불가: " + (ForeignReason(Name) ?? ""),
        TargetDatabaseKind.Final1 => "NAIMS2 · 신세대(Final1)" + WarningSuffix,
        TargetDatabaseKind.Legacy0 => "NAIMS2 · 구세대(Legacy0)" + WarningSuffix,
        _ => $"NAIMS2 · 세대 섞임(프로브 {ProbeColumnsPresent}/{ProbeCount}) — 타겟 불가",
    };

    /// <summary>구조 경고(타겟으로 고르는 것은 막지 않는다). 없으면 빈 문자열.</summary>
    private string WarningSuffix => string.IsNullOrEmpty(Detail) ? "" : " ⚠ " + Detail;

    /// <summary>
    /// 판정 규칙. 세대 프로브는 "열이 있나" 를 보므로, 그 열이 달린 <b>표</b>가 하나도 없으면
    /// 구세대가 아니라 NAIMS2 가 아닌 것이다(2026-12-01 master 사고 — <see cref="TargetNotNaims2Exception"/>).
    /// </summary>
    /// <param name="name">DB 이름.</param>
    /// <param name="probeTablesPresent">세대 프로브가 보는 표 중 실재하는 표 수.</param>
    /// <param name="probeColumnsPresent">세대 프로브 열 중 실재하는 열 수.</param>
    /// <param name="probeCount">세대 프로브 수.</param>
    public static TargetDatabaseKind Classify(string name, int probeTablesPresent, int probeColumnsPresent, int probeCount)
    {
        if (DbToDbOptions.ProtectedDatabases.Contains(name ?? "")) return TargetDatabaseKind.System;
        if (probeTablesPresent <= 0) return TargetDatabaseKind.NotNaims2;
        if (ForeignReason(name) != null) return TargetDatabaseKind.Foreign;
        if (probeCount > 0 && probeColumnsPresent == probeCount) return TargetDatabaseKind.Final1;
        if (probeColumnsPresent == 0) return TargetDatabaseKind.Legacy0;
        return TargetDatabaseKind.Mixed;
    }

    /// <summary>규칙 파일(foreignTargetDatabases)에 이름이 있으면 그 사유, 없으면 null.</summary>
    public static string? ForeignReason(string? name) =>
        MigrationRules.Model.ForeignTargetDatabases
            .FirstOrDefault(f => f.Name.Equals(name ?? "", StringComparison.OrdinalIgnoreCase))?.Reason;
}
