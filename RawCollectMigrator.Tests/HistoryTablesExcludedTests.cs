using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 사용자 결정(12-15·12-16): 이력은 이 프로그램이 이관하지 않는다 — 별도 보관.
/// 변경이력(CD_CHANGE_LOG·CD_BACKUP_LOG·CCF2CD_LOG)과 배포관리(DB_DIST_LOG·DIST_TO 등)는
/// 기본 옵션이 분류째 제외한다. 누가 기본값을 비우면 이력이 신규 DB 로 들어가므로 여기서 못박는다.
/// </summary>
public sealed class HistoryTablesExcludedTests
{
    static HistoryTablesExcludedTests()
    {
        if (!File.Exists(MigrationRules.RulesPath))
        {
            var src = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "RawCollectMigrator", "Features", "DbToDb", "mapping_rules.json"));
            if (File.Exists(src)) MigrationRules.RulesPath = src;
        }
    }

    [Fact]
    public void Default_options_exclude_history_and_distribution_categories()
    {
        var excluded = new DbToDbOptions().ExcludeCategories;
        Assert.Contains("변경이력", excluded);
        Assert.Contains("배포관리", excluded);
    }

    [Theory]
    [InlineData("CD_CHANGE_LOG")]
    [InlineData("CD_BACKUP_LOG")]
    [InlineData("CCF2CD_LOG")]
    [InlineData("DB_DIST_LOG")]
    [InlineData("DIST_TO")]
    public void History_source_tables_belong_to_an_excluded_category(string source)
    {
        var excluded = new DbToDbOptions().ExcludeCategories;
        var entry = MigrationRules.Model.Plan.Single(p =>
            string.Equals(p.Source, source, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(entry.Category, excluded);
    }
}
