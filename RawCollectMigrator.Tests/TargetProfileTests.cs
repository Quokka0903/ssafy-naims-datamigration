using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 261103 종합묶음 1~7 값 변환 단위 테스트 (DB 불필요).
///
/// <para>
/// 여기서 지키는 것은 "숫자가 맞나" 가 아니라 <b>틀렸을 때 드러나나</b> 다.
/// 이 묶음의 ENUM 변환은 대상 열에 CHECK 가 거의 없어(실측 2026-11-04: PREC_ANALYSIS 1건뿐)
/// 종전 0-based 값을 넣어도 INSERT 가 <b>성공한다</b>. DB 가 막아 주지 않으므로
/// 규칙이 맞는지는 여기서만 보증된다.
/// </para>
/// </summary>
public sealed class TargetProfileTests
{
    static TargetProfileTests()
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
    private static TargetProfile Legacy => TargetProfile.ForGeneration(SchemaGeneration.Legacy0);

    // ── 1) 거리: km → m ──────────────────────────────────────────

    [Theory]
    [InlineData("STD_NB_SNIPPET", "DISTANCE_M")]
    [InlineData("STD_TR_SNIPPET", "DISTANCE_M")]
    [InlineData("STD_AI_SNIPPET", "DET_DISTANCE_M")]
    [InlineData("STD_ACTV_SONAR", "DET_RANGE_M")]
    [InlineData("STD_CLASSES", "DET_RANGE_M")]
    [InlineData("STD_WEAPON", "ATTACK_RANGE_M")]
    public void Distance_km_becomes_m(string table, string column)
    {
        Assert.Equal(12_500d, Convert.ToDouble(Final.Transform(table, column, 12.5)));
    }

    [Fact]
    public void Distance_is_untouched_on_legacy_generation()
    {
        Assert.Equal(12.5d, Convert.ToDouble(Legacy.Transform("STD_NB_SNIPPET", "DISTANCE_M", 12.5)));
    }

    // ── 2) DELETED: 상수가 아니라 값맵이어야 한다 (11번 N1) ──────

    [Theory]
    [InlineData(0, 1)]   // 정상
    [InlineData(1, 2)]   // 임시삭제
    public void Deleted_is_mapped_not_constant(int legacy, int expected)
    {
        Assert.Equal((long)expected,
            Convert.ToInt64(Final.Transform("STD_SIGNATURES", "DELETED", legacy)));
    }

    // docs/11 §N1 및 16표 변환 명세: 같은 이름의 소스 값을 상수로 덮지 않는다.
    [Theory]
    [InlineData("STD_ACTV_SONAR")]
    [InlineData("STD_AI_SNIPPET")]
    [InlineData("STD_CLASSES")]
    [InlineData("STD_COUNTRY_CODES")]
    [InlineData("STD_NB_SIG_SNIPPET_LINK")]
    [InlineData("STD_NB_SNIPPET")]
    [InlineData("STD_PULSES")]
    [InlineData("STD_PULSE_SEGMENTS")]
    [InlineData("STD_REFERENCE_DATA")]
    [InlineData("STD_SIGNATURES")]
    [InlineData("STD_TRANSIENT")]
    [InlineData("STD_TR_FRAME")]
    [InlineData("STD_TR_FRAME_SNIPPET_LINK")]
    [InlineData("STD_TR_SNIPPET")]
    [InlineData("STD_VESSEL_DATA")]
    [InlineData("STD_WEAPON")]
    public void All_sixteen_source_deleted_columns_follow_the_generation_value_map(string table)
    {
        Assert.Equal(1L, Convert.ToInt64(Final.Transform(table, "DELETED", 0)));
        Assert.Equal(2L, Convert.ToInt64(Final.Transform(table, "DELETED", 1)));
        Assert.Null(Final.Transform(table, "DELETED", null));
        Assert.IsType<DBNull>(Final.Transform(table, "DELETED", DBNull.Value));
        Assert.Equal(0L, Convert.ToInt64(Legacy.Transform(table, "DELETED", 0)));
        Assert.Equal(1L, Convert.ToInt64(Legacy.Transform(table, "DELETED", 1)));
    }

    /// <summary>
    /// 이 시험이 막는 사고: DELETED 를 상수 1 로 채우면 레거시에서 <b>삭제 표시된 행이
    /// 정상으로 되살아난다</b>. 실측(2026-11-04) STD_SIGNATURES 에 DELETED=1 이 10행 있었다.
    /// </summary>
    [Fact]
    public void Deleted_rows_do_not_come_back_alive()
    {
        var migrated = Convert.ToInt64(Final.Transform("STD_SIGNATURES", "DELETED", 1));
        Assert.NotEqual(1L, migrated);    // 1 = 정상. 삭제 행이 정상이 되면 안 된다.
        Assert.Equal(2L, migrated);       // 2 = 임시삭제
    }

    // ── 3) PROCESSING_STATE 통합 ─────────────────────────────────

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 5)]
    [InlineData(4, 6)]
    public void RawCollectSig_processing_state_follows_bundle_A(int legacy, int expected)
    {
        Assert.Equal((long)expected,
            Convert.ToInt64(Final.Transform("RAW_COLLECT_SIG", "PROCESSING_STATE", legacy)));
    }

    /// <summary>RAW_SCHANNEL_INFO 는 0→2 다. 다른 표와 계수가 다르니 표별로 본다.</summary>
    [Fact]
    public void SchannelInfo_processing_state_starts_at_two()
    {
        Assert.Equal(2L, Convert.ToInt64(Final.Transform("RAW_SCHANNEL_INFO", "PROCESSING_STATE", 0)));
    }

    /// <summary>
    /// 종전 1 은 이 열에서 쓰이지 않는다. 조용히 통과시키지 않고 드러내야 한다 —
    /// 알림 경로가 없으면 예외, 있으면 원값 유지 + 경고.
    /// </summary>
    [Fact]
    public void Forbidden_legacy_value_is_surfaced_not_swallowed()
    {
        Assert.Throws<InvalidDataException>(
            () => Final.Transform("RAW_SCHANNEL_INFO", "PROCESSING_STATE", 1));

        string? warned = null;
        var kept = Final.Transform("RAW_SCHANNEL_INFO", "PROCESSING_STATE", 1, m => warned = m);
        Assert.NotNull(warned);
        Assert.Equal(1L, Convert.ToInt64(kept));
    }

    /// <summary>규칙에 없는 값도 조용히 통과하면 안 된다.</summary>
    [Fact]
    public void Unmapped_value_is_surfaced()
    {
        Assert.Throws<InvalidDataException>(
            () => Final.Transform("RAW_COLLECT_SIG", "PROCESSING_STATE", 99));
    }

    // ── 4) +1 계열 ───────────────────────────────────────────────

    [Theory]
    [InlineData("PREC_SRC_SIG", "PREC_SRC_SIG_TYPE", 0, 1)]
    [InlineData("PREC_SRC_SIG", "PREC_SRC_SIG_TYPE", 3, 4)]
    [InlineData("RAW_COLLECT_SIG", "ACCESS_LEVEL", 0, 1)]
    [InlineData("PREC_SRC_SS_SIG_EVENT", "MANUAL_AUTO", 1, 2)]
    [InlineData("STD_DIST_LIST", "IAUDIOINCLUDE", 2, 3)]
    [InlineData("STD_HARMONICS", "PREDOMINANCE", 0, 1)]
    public void Plus_one_columns(string table, string column, int legacy, int expected)
    {
        Assert.Equal((long)expected, Convert.ToInt64(Final.Transform(table, column, legacy)));
    }

    // ── 5) E20 MODE: 0 만 바꾸고 나머지는 통과 ───────────────────

    [Theory]
    [InlineData(0, 128)]
    [InlineData(128, 128)]
    [InlineData(129, 129)]
    public void Segment_mode_passes_through_except_zero(int legacy, int expected)
    {
        Assert.Equal((long)expected,
            Convert.ToInt64(Final.Transform("PREC_SRC_SS_SIG_SEGMENT", "MODE", legacy)));
    }

    // ── 6) NULL 은 NULL ─────────────────────────────────────────

    [Fact]
    public void Null_stays_null()
    {
        Assert.Null(Final.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", null));
        Assert.IsType<DBNull>(Final.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", DBNull.Value)!);
    }

    // ── 7) 멱등이 아니다 — 두 번 걸면 틀린다 ────────────────────

    /// <summary>
    /// <b>이 시험은 버그를 막는 것이 아니라 위험을 고정한다.</b>
    /// Transform 은 멱등이 아니다. 호출 지점이 둘이 되면 +1 이 +2 가 되고,
    /// 거리는 ×1,000,000 이 된다. 그래서 호출은 TransformMapped 한 곳뿐이어야 한다.
    /// 이 성질이 사라지면(= 멱등이 되면) 아래가 깨지고, 그때 설계 전제를 다시 본다.
    /// </summary>
    [Fact]
    public void Transform_is_not_idempotent_by_design()
    {
        var once = Final.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", 0);
        var twice = Final.Transform("RAW_COLLECT_SIG", "ACCESS_LEVEL", once);
        Assert.Equal(1L, Convert.ToInt64(once));
        Assert.Equal(2L, Convert.ToInt64(twice));   // 두 번 걸면 틀린 값

        var d1 = Final.Transform("STD_NB_SNIPPET", "DISTANCE_M", 1.0);
        var d2 = Final.Transform("STD_NB_SNIPPET", "DISTANCE_M", d1);
        Assert.Equal(1_000d, Convert.ToDouble(d1));
        Assert.Equal(1_000_000d, Convert.ToDouble(d2));
    }

    // ── 8) 보조정보 (11번 D2) ───────────────────────────────────

    /// <summary>
    /// DET_SONAR 는 enum 이 아니라 blob 코덱 선택자다. 2009 가 아니면 클라이언트가
    /// 레거시 .alg 바이트를 UOTUSUB 코덱으로 파싱해 깨진다.
    /// </summary>
    [Fact]
    public void Supplement_det_sonar_marks_logsheet_bytes()
    {
        Assert.Equal(2009, Final.SupplementDetSonar);
        Assert.Equal(2009, Legacy.SupplementDetSonar);   // 코덱 선택자는 세대와 무관하다
    }

    /// <summary>해역 코드는 이미 1기반이다 — +1 하지 않는다. 미상은 0(1 로 단정하지 않는다).</summary>
    [Theory]
    [InlineData("동해", 1)]
    [InlineData("남해", 2)]
    [InlineData("서해", 3)]
    [InlineData("괌근해", 4)]
    [InlineData("하와이해", 5)]
    [InlineData("기타", 6)]
    public void Sea_area_is_already_one_based(string name, int expected)
    {
        Assert.Equal(expected, Final.SeaAreaCode(name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("알 수 없는 해역")]
    public void Unknown_sea_area_is_zero_not_one(string? name)
    {
        Assert.Equal(0, Final.SeaAreaCode(name));
    }

    // ── 9) 컬럼 개명 ────────────────────────────────────────────

    /// <summary>
    /// 같은 소스명이 표마다 다른 타겟으로 간다. 전역 별칭으로는 적을 수 없는 경우라
    /// 표별 규칙이 실제로 표를 구분하는지 본다.
    /// </summary>
    [Fact]
    public void Distance_km_renames_differently_per_table()
    {
        Assert.Equal("DISTANCE_M", MigrationRules.RenamedTarget("STD_NB_SNIPPET", "DISTANCE_KM"));
        Assert.Equal("DET_DISTANCE_M", MigrationRules.RenamedTarget("STD_AI_SNIPPET", "DISTANCE_KM"));
        Assert.Null(MigrationRules.RenamedTarget("STD_SIGNATURES", "DISTANCE_KM"));
        Assert.Null(MigrationRules.RenamedTarget(null, "DISTANCE_KM"));
    }

    [Fact]
    public void Processing_state_is_renamed_only_on_final_generation()
    {
        Assert.Equal("OPERATION_STATE", Final.ResolveColumn("PREC_SRC_SIG", "PROCESSING_STATE"));
        Assert.Equal("PROCESSING_STATE", Legacy.ResolveColumn("PREC_SRC_SIG", "PROCESSING_STATE"));
    }

    // ── 10) 세대 기본값 ────────────────────────────────────────

    [Fact]
    public void Generation_defaults_differ_for_deleted()
    {
        Assert.Equal(1, Final.Default("DELETED"));
        Assert.Equal(0, Legacy.Default("DELETED"));
        Assert.Equal(1, Final.Default("IS_LEGACY"));
        Assert.Equal(0, Final.Default("IS_TRAINING"));   // 묶음에서 바뀌지 않았다
        Assert.Null(Final.Default("SOME_UNKNOWN_COLUMN"));
    }

    // ── 11) 시각 열 규칙이 되살아나지 않는지 ───────────────────

    /// <summary>
    /// D1-b 가 종결되기 전까지 시각 열에는 변환 규칙이 있어서는 안 된다.
    /// 타겟은 '그램 첫 행 기준 상대 ms' 인데 레거시 값은 epoch 초(코드) 또는
    /// 자정 이후 초(실데이터)로 엇갈려, 어느 쪽을 ×1,000 해도 틀린다.
    /// 누군가 규칙을 되살리면 여기서 걸린다.
    /// </summary>
    [Theory]
    [InlineData("STD_NB_SNIPPET", "A_START_MILLISEC")]
    [InlineData("STD_NB_SNIPPET", "A_END_MILLISEC")]
    [InlineData("STD_AI_SNIPPET", "A_START_MICROSEC")]
    [InlineData("STD_TR_SNIPPET", "A_START_MICROSEC")]
    public void Time_columns_have_no_conversion_rule_until_d1b_is_settled(string table, string column)
    {
        Assert.Null(MigrationRules.ValueTransform(table, column));
        Assert.Null(MigrationRules.ColumnRule(table, column));
    }

    /// <summary>
    /// 규칙만 지우고 별칭을 남기면 소스 '초' 값이 µs 컬럼에 그대로 들어간다 — 더 나쁘다.
    /// 별칭도 함께 없어야 한다.
    /// </summary>
    [Fact]
    public void Time_aliases_are_gone_too()
    {
        Assert.False(MigrationRules.Aliases.ContainsKey("A_START_TIME"));
        Assert.False(MigrationRules.Aliases.ContainsKey("A_END_TIME"));
    }

    // ── 12) 탐지종류 값 영역 (M1) ───────────────────────────────
    //
    //   규격 E22/E23 = 1 AI · 2 TR · 4 Unknown. 0 은 정의돼 있지 않고,
    //   클라이언트가 「결함(0)」으로 전시한다. DB 에 CHECK 가 없어
    //   0 을 넣어도 INSERT 는 성공한다 — 그래서 여기서만 보증된다.

    public static TheoryData<string, string> DetTypeColumns => new()
    {
        { "PREC_SRC_SS_SIG_EVENT", "DETECTING_TYPE" },
        { "PREC_SRC_SS_SIG_SEGMENT", "DETECT_TYPE" },
    };

    [Theory]
    [MemberData(nameof(DetTypeColumns))]
    public void Det_type_zero_becomes_unknown_four(string table, string column)
    {
        Assert.Equal(4, Final.Coerce(table, column, 0));
        Assert.Equal(4, Final.Coerce(table, column, null));       // 값 없음 = 미상
    }

    [Theory]
    [MemberData(nameof(DetTypeColumns))]
    public void Det_type_allowed_values_pass_through(string table, string column)
    {
        Assert.Equal(1, Final.Coerce(table, column, 1));
        Assert.Equal(2, Final.Coerce(table, column, 2));
        Assert.Equal(4, Final.Coerce(table, column, 4));
    }

    /// <summary>
    /// 이 열들은 261103 묶음 SQL 이 건드린 적이 없다(실측: enum_final·enum_plus1 어느 SQL 에도 없다).
    /// 0 은 구세대에서도 규격 밖이었다 — 세대로 가르면 구세대 DB 에 계속 0 이 들어간다.
    /// </summary>
    [Theory]
    [MemberData(nameof(DetTypeColumns))]
    public void Det_type_coercion_is_generation_independent(string table, string column)
    {
        Assert.Equal(Final.Coerce(table, column, 0), Legacy.Coerce(table, column, 0));
        Assert.Equal(4, Legacy.Coerce(table, column, 0));
        Assert.Equal(1, Legacy.Coerce(table, column, 1));
    }

    /// <summary>영역 밖 값은 조용히 넘어가지 않는다 — 처리자가 없으면 예외다.</summary>
    [Theory]
    [MemberData(nameof(DetTypeColumns))]
    public void Det_type_out_of_domain_value_is_surfaced(string table, string column)
    {
        var ex = Assert.Throws<InvalidDataException>(() => Final.Coerce(table, column, 3));
        Assert.Contains(column, ex.Message);
        Assert.Contains("3", ex.Message);
    }

    /// <summary>처리자가 있으면 알리고 미상으로 적재한다 — 행을 잃지 않되 조용하지도 않다.</summary>
    [Fact]
    public void Det_type_out_of_domain_warns_and_falls_back_to_unknown()
    {
        var warned = new List<string>();
        int v = Final.Coerce("PREC_SRC_SS_SIG_EVENT", "DETECTING_TYPE", 7, warned.Add);
        Assert.Equal(4, v);
        Assert.Single(warned);
        Assert.Contains("E22", warned[0]);
    }

    [Theory]
    [InlineData("AI", 1)]
    [InlineData("TR", 2)]
    [InlineData("ai", 1)]          // 고정폭 라인의 대소문자를 믿지 않는다
    [InlineData(" TR ", 2)]        // 고정폭 3칸이라 공백이 섞인다
    [InlineData("", 4)]            // 칸이 빈 행이 실재한다 → 미상
    [InlineData(null, 4)]
    [InlineData("XX", 4)]          // 모르는 코드도 미상(규격에 그 값이 있다)
    public void Det_type_text_codes_map_to_spec_values(string? text, int expected)
    {
        Assert.Equal(expected,
            Final.CoerceFromText("PREC_SRC_SS_SIG_EVENT", "DETECTING_TYPE", text));
    }

    /// <summary>SSOT 에 영역이 없는 컬럼은 조용히 통과시키지 않는다(설계 누락 방지).</summary>
    [Fact]
    public void Coerce_without_ssot_domain_throws()
    {
        Assert.Throws<InvalidDataException>(
            () => Final.Coerce("STD_NB_SNIPPET", "DISTANCE_M", 0));
    }

    /// <summary>값 영역은 세대 전환(valueTransforms)과 섞이지 않는다 — 두 벌로 적지 않는다.</summary>
    [Theory]
    [MemberData(nameof(DetTypeColumns))]
    public void Det_type_has_no_value_transform_rule(string table, string column)
    {
        Assert.Null(MigrationRules.ValueTransform(table, column));
        Assert.NotNull(MigrationRules.EnumDomain(table, column));
    }

    // ══════════ [찾기:시각열] 발췌 단주기 시각 열 꼴 ══════════
    /// <summary>
    /// 2026-11-05 에 NAIMS2 가 자정 offset μs 열을 지우고 절대 시각 <c>datetime2(7)</c> 열로 바꿨다.
    /// <b>어느 쪽 이름을 코드에 박으면 박지 않은 환경에서 INSERT 자체가 실패한다</b> —
    /// 11-04 의 <c>PROCESSING_STATE → OPERATION_STATE</c> 사고와 같은 유형이고,
    /// 11-30 에 실제로 신세대 이름을 박아 구세대 타겟을 깨뜨렸다. 그래서 두 꼴을 시험으로 지킨다.
    ///
    /// <para>세대 프로브(묶음 1~7)로는 이 삭제를 가릴 수 없다 — 그래서 판정이 세대와 <b>따로</b> 있다.</para>
    /// </summary>
    [Theory]
    [InlineData("PREC_SRC_SS_SIG_EVENT")]
    [InlineData("PREC_SRC_SS_SIG_SEGMENT")]
    public void Ss_time_columns_absolute_kind(string table)
    {
        var p = TargetProfile.ForGeneration(SchemaGeneration.Final1, SsTimeColumnKind.Absolute);

        Assert.Equal("START_DATETIME", p.SsTimeColumn(table, start: true));
        Assert.Equal("END_DATETIME", p.SsTimeColumn(table, start: false));
        Assert.True(p.SsTimeIsAbsolute(table));
    }

    [Theory]
    [InlineData("PREC_SRC_SS_SIG_EVENT")]
    [InlineData("PREC_SRC_SS_SIG_SEGMENT")]
    public void Ss_time_columns_day_offset_kind(string table)
    {
        var p = TargetProfile.ForGeneration(SchemaGeneration.Legacy0, SsTimeColumnKind.DayOffsetMicros);

        Assert.Equal("START_MICROSEC", p.SsTimeColumn(table, start: true));
        Assert.Equal("END_MICROSEC", p.SsTimeColumn(table, start: false));
        Assert.False(p.SsTimeIsAbsolute(table));
    }

    /// <summary>세대만 주면 꼴을 추정한다 — 실행 경로는 ProbeAsync 로 재지만, 오프라인 기본값도 뜻이 맞아야 한다.</summary>
    [Theory]
    [InlineData(SchemaGeneration.Final1, "START_DATETIME")]
    [InlineData(SchemaGeneration.Legacy0, "START_MICROSEC")]
    public void Ss_time_columns_default_follows_generation(SchemaGeneration gen, string expected)
    {
        Assert.Equal(expected,
            TargetProfile.ForGeneration(gen).SsTimeColumn("PREC_SRC_SS_SIG_EVENT", start: true));
    }

    /// <summary>
    /// 두 꼴이 다 있는 중간 상태는 <b>가정하지 않고 중단</b>한다(세대가 섞였을 때와 같은 태도).
    /// 유니크 인덱스가 삭제 전/후로 다른 열에 걸려 있어 한쪽만 채우면 반대쪽에서 실패한다.
    /// </summary>
    [Fact]
    public void Ss_time_columns_both_kinds_present_throws_with_fix()
    {
        var p = TargetProfile.ForGeneration(SchemaGeneration.Final1, SsTimeColumnKind.Both);

        var ex = Assert.Throws<InvalidOperationException>(
            () => p.SsTimeColumn("PREC_SRC_SS_SIG_EVENT", start: true));
        Assert.Contains("50_DropLegacyTimeColumns", ex.Message);      // 무엇을 하면 되는지 말해야 한다

        Assert.Throws<InvalidOperationException>(
            () => p.SsTimeIsAbsolute("PREC_SRC_SS_SIG_EVENT"));       // 값 바인딩 쪽도 같이 막힌다
    }

    /// <summary>재지 않은 표는 조용히 한쪽을 돌려주지 않는다 — 그러면 그 환경에서 INSERT 가 터진다.</summary>
    [Fact]
    public void Ss_time_columns_unprobed_table_throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => TargetProfile.ForGeneration(SchemaGeneration.Final1)
                               .SsTimeColumn("RAW_SCHANNEL_SS_EVENT", start: true));
        Assert.Contains("ssTimeColumns.tables", ex.Message);
    }

    /// <summary>SSOT 선언이 소스가 재는 표와 같아야 한다(한쪽만 늘어나면 조용히 구멍이 난다).</summary>
    [Fact]
    public void Ss_time_columns_ssot_declares_both_tables()
    {
        var spec = MigrationRules.Model.SsTimeColumns;
        Assert.True(spec.IsComplete, "mapping_rules.json 의 ssTimeColumns 선언이 불완전합니다.");
        Assert.Equal(SsTimeTablesExpected.OrderBy(x => x), spec.Tables.OrderBy(x => x));
    }

    /// <summary>소스(<c>ExtractRowInserter</c>)가 시각 열 꼴을 묻는 표. SSOT 와 같아야 한다.</summary>
    private static readonly string[] SsTimeTablesExpected =
        { "PREC_SRC_SS_SIG_EVENT", "PREC_SRC_SS_SIG_SEGMENT" };
}
