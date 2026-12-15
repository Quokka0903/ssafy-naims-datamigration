using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 이관된 수집·발췌 루트는 「미할당」으로 넘어가고 분석 결과는 가져오지 않는다(사용자 결정 12-15).
///
/// <para>
/// 클라이언트는 목록에서 PREC_SRC_SIG 를 고르는 순간 OPERATION_STATE 를 자식(PREC_ANALYSIS)으로
/// 다시 정한다 — 살아 있는 자식이 없으면 1(미할당). 이관기가 1 을 쓰고 분석 결과를 하나도 넣지 않으면
/// 이관 직후 값과 선택 뒤 값이 같다. 이 시험은 그 두 전제(상태값 1, 분석 표 무적재)를 못 박는다.
/// </para>
/// </summary>
public sealed class UnassignedStateTests
{
    static UnassignedStateTests()
    {
        if (!File.Exists(MigrationRules.RulesPath))
        {
            var src = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "RawCollectMigrator", "Features", "DbToDb", "mapping_rules.json"));
            if (File.Exists(src)) MigrationRules.RulesPath = src;
        }
    }

    private static TargetProfile Final => TargetProfile.ForGeneration(SchemaGeneration.Final1);

    /// <summary>이관기는 상태 열에 종전 0(미할당)을 넘기고, 신세대는 그것을 1 로 옮긴다.</summary>
    [Fact]
    public void Migrated_roots_start_as_unassigned()
    {
        Assert.Equal(1L, Convert.ToInt64(Final.Transform("PREC_SRC_SIG", "OPERATION_STATE", 0)));
        Assert.Equal(1L, Convert.ToInt64(Final.Transform("RAW_COLLECT_SIG", "PROCESSING_STATE", 0)));
    }

    /// <summary>
    /// 이관기 소스 어디에도 분석 결과 표(PREC_SRC_ 가 아닌 PREC_*)로 INSERT 하는 문장이 없다.
    /// PREC_SRC_* 는 발췌 원본(루트·보조정보·협대역·단주기)이라 분석 결과가 아니다.
    /// </summary>
    [Fact]
    public void No_analysis_result_table_is_written()
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "RawCollectMigrator"));
        if (!Directory.Exists(root)) return; // 소스 트리가 없는 환경(배포 폴더)에서는 건너뛴다

        var insert = new Regex(@"\b(INSERT\s+INTO|UPDATE|MERGE\s+INTO)\s+(PREC_(?!SRC_)\w+)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var hits = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => insert.Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();

        Assert.True(hits.Count == 0, "분석 결과 표에 쓰는 문장: " + string.Join(" | ", hits));
    }
}
