using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 표 한 개를 이관하기 전 계획 점검(<see cref="TableMigrator.FindPlanError"/>)과 행 실패 사유 분류(<see cref="TableMigrator.SkipKindOf"/>).
/// 계획의 소스 PK·FK 컬럼명이 실제 소스에 없으면 <c>row[컬럼]</c> 이 조용히 null → 0 센티넬로 채워져 엉뚱한 부모에 붙으므로
/// INSERT 전에 막아야 한다. 사유 분류는 게이트 자동 채점이 쓴다(파일 부재와 코드 결함을 같은 무게로 세면 이관 전체가 막힌다).
/// </summary>
public sealed class TablePlanCheckTests
{
    private static readonly TablePlan Plan = new()
    {
        SourceTable = "SYN_CHILD", TargetTable = "STD_SYN_CHILD", SourcePk = "CHILD_ID",
        ForeignKeys = [new ForeignKeyLink("PARENT_ID", "SYN_PARENT", "REF_SYN_PARENT_ID", false)],
    };

    private static List<ColumnInfo> Src(params string[] names) => names.Select((n, i) => new ColumnInfo { Name = n, DataType = "NUMBER", Ordinal = i }).ToList();
    private static List<TargetColumn> Tgt(params string[] names) => names.Select((n, i) => new TargetColumn { Name = n, DataType = "int", Ordinal = i }).ToList();

    [Fact]
    public void A_consistent_plan_has_no_error()
    {
        Assert.Null(TableMigrator.FindPlanError(Plan, Src("CHILD_ID", "PARENT_ID", "X"), Tgt("RECORD_ID", "X")));
    }

    [Fact]
    public void Empty_source_or_target_columns_are_reported_before_anything_is_inserted()
    {
        Assert.Contains("소스 컬럼을 읽지 못함", TableMigrator.FindPlanError(Plan, Src(), Tgt("RECORD_ID")));
        Assert.Contains("STD_SYN_CHILD 스키마 없음", TableMigrator.FindPlanError(Plan, Src("CHILD_ID"), Tgt()));
    }

    [Fact]
    public void A_source_pk_column_the_source_does_not_have_is_a_plan_error()
    {
        var msg = TableMigrator.FindPlanError(Plan, Src("OTHER_ID", "PARENT_ID"), Tgt("RECORD_ID"));
        Assert.Contains("플랜 오류", msg);
        Assert.Contains("CHILD_ID", msg);
    }

    [Fact]
    public void A_foreign_key_source_column_the_source_does_not_have_is_a_plan_error()
    {
        var msg = TableMigrator.FindPlanError(Plan, Src("CHILD_ID"), Tgt("RECORD_ID"));
        Assert.Contains("플랜 오류", msg);
        Assert.Contains("PARENT_ID", msg);
        Assert.Contains("SYN_PARENT", msg);
    }

    [Fact]
    public void Column_name_checks_ignore_case()
    {
        Assert.Null(TableMigrator.FindPlanError(Plan, Src("child_id", "parent_id"), Tgt("RECORD_ID")));
    }

    [Fact]
    public void Row_failure_reasons_are_classified_so_the_gate_can_tell_data_from_defects()
    {
        Assert.Equal(SkipKind.ManualDiscard, TableMigrator.SkipKindOf(new SnippetContentProvider.ManualFileDiscardException("x")));
        Assert.Equal(SkipKind.MissingFile, TableMigrator.SkipKindOf(new FileNotFoundException("x")));
        Assert.Equal(SkipKind.MissingFile, TableMigrator.SkipKindOf(new IOException("x")));
        Assert.Equal(SkipKind.Exception, TableMigrator.SkipKindOf(new InvalidOperationException("x")));
        Assert.Equal(SkipKind.Exception, TableMigrator.SkipKindOf(new ArgumentException("x")));
    }

    [Fact]
    public void Target_to_source_map_uses_only_really_mapped_columns_case_insensitively()
    {
        var map = TableMigrator.BuildTargetToSourceMap(Plan, Src("CHILD_ID", "PARENT_ID", "NAME_X", "ONLY_SRC"), Tgt("RECORD_ID", "NAME_X", "ONLY_TGT"));
        Assert.Equal("NAME_X", map["name_x"]);
        Assert.DoesNotContain("ONLY_TGT", map.Keys);
        Assert.Equal("CHILD_ID", map["RECORD_ID"]);   // 소스의 첫 <TABLE>_ID 컬럼은 RECORD_ID 로 대응된다(IDENTITY 라 INSERT 에는 안 쓴다)
    }
}
