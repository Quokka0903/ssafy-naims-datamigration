using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 신규 DB 에서 삭제된 타겟 표(mapping_rules.json retiredTargetTables)를 이관 루프가 건너뛸지 가린다.
/// 타겟에 그 표가 <b>없을 때만</b> 건너뛴다 — 있으면 옛 세대 DB 이므로 종전대로 이관한다.
/// </summary>
internal static class RetiredTargets
{
    /// <summary>건너뛸 사유(로그용). 건너뛰지 않으면 null.</summary>
    /// <param name="targetTable">계획의 타겟 표.</param>
    /// <param name="targetColumnCount">타겟 스키마에서 읽은 그 표의 열 수(0 이면 표가 없다).</param>
    internal static string? SkipReason(string targetTable, int targetColumnCount)
    {
        if (targetColumnCount > 0) return null;
        return MigrationRules.Model.RetiredTargetTables
            .FirstOrDefault(r => r.Name.Equals(targetTable, StringComparison.OrdinalIgnoreCase))?.Reason;
    }
}
