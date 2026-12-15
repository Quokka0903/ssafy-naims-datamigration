using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 2026-12-15 개발 DB 덤프: STD_CD_BACKUP_LOG · STD_CCF2CD_LOG 표가 삭제돼 있었다.
/// 이관 계획에는 남아 있어 그대로면 「타겟 스키마 없음」 → 표 전체 실패 → 커밋 차단이다.
/// 규칙 파일에 적은 표만, 타겟에 실제로 없을 때만 건너뛰고 나머지는 종전처럼 실패로 센다.
/// </summary>
public sealed class RetiredTargetsTests
{
    static RetiredTargetsTests()
    {
        if (!File.Exists(MigrationRules.RulesPath))
        {
            var src = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "RawCollectMigrator", "Features", "DbToDb", "mapping_rules.json"));
            if (File.Exists(src)) MigrationRules.RulesPath = src;
        }
    }

    [Theory]
    [InlineData("STD_CD_BACKUP_LOG")]
    [InlineData("STD_CCF2CD_LOG")]
    [InlineData("std_cd_backup_log")]
    public void Listed_table_missing_in_target_is_skipped_with_reason(string table)
    {
        var reason = RetiredTargets.SkipReason(table, 0);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData("STD_CD_BACKUP_LOG")]
    [InlineData("STD_CCF2CD_LOG")]
    public void Listed_table_present_in_target_is_migrated_as_before(string table)
    {
        Assert.Null(RetiredTargets.SkipReason(table, 6));
    }

    /// <summary>목록에 없는 표가 타겟에 없으면 건너뛰지 않는다 — 실패로 남아 커밋을 막는다.</summary>
    [Theory]
    [InlineData("STD_CLASSES")]
    [InlineData("STD_CD_CHANGE_LOG")]
    [InlineData("")]
    public void Unlisted_missing_table_is_not_skipped(string table)
    {
        Assert.Null(RetiredTargets.SkipReason(table, 0));
    }

    [Fact]
    public void Retired_tables_are_the_two_confirmed_by_the_1215_dump()
    {
        var names = MigrationRules.Model.RetiredTargetTables.Select(r => r.Name).OrderBy(n => n).ToList();
        Assert.Equal(["STD_CCF2CD_LOG", "STD_CD_BACKUP_LOG"], names);
    }
}
