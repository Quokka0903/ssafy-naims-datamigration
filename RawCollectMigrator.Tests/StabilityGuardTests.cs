using System.IO;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 2026-12-12 독립 검토에서 확인된 안정성 결함의 재발 방지 시험(DB 없이 도는 판정·가드 부분).
/// 각 시험은 고친 동작을 붙든다 — 기대값을 약하게 바꿔 맞추지 않는다.
/// </summary>
public sealed class StabilityGuardTests
{
    // ── 1. Commit 은 테이블 전체 실패를 안고 커밋하지 않는다 ─────────────────────────
    [Fact]
    public void Commit_is_not_blocked_when_no_table_failed()
    {
        var report = new MigrationReport();
        report.Tables.Add(new TableResult { Source = "CLASSES", Target = "STD_CLASSES", Inserted = 5 });
        Assert.Null(DbToDbExecutor.CommitBlockReason(report));
    }

    [Fact]
    public void Row_level_errors_and_skips_alone_do_not_block_commit()
    {
        // 행 단위 오류·스킵은 게이트가 사람에게 보이는 몫이다 — 여기서 막으면 알려진 오류 8건이 있는 기준본이 영원히 커밋 못 한다.
        var t = new TableResult { Source = "VESSEL_DATA", Target = "STD_VESSEL_DATA", Inserted = 3, Skipped = 8 };
        t.Errors.Add("행 PK=1 스킵: FK 부모 미이관");
        t.AddSkipReason(SkipKind.FkParentMissing);
        var report = new MigrationReport();
        report.Tables.Add(t);
        Assert.Null(DbToDbExecutor.CommitBlockReason(report));
    }

    [Fact]
    public void A_table_level_failure_blocks_commit_and_names_the_table()
    {
        var ok = new TableResult { Source = "CLASSES", Target = "STD_CLASSES", Inserted = 5 };
        var failed = new TableResult { Source = "TR_FRAME", Target = "STD_TR_FRAME" };
        failed.RecordTableFailure("시간 초과");
        var report = new MigrationReport();
        report.Tables.Add(ok);
        report.Tables.Add(failed);

        var why = DbToDbExecutor.CommitBlockReason(report);

        Assert.NotNull(why);
        Assert.Contains("TR_FRAME", why);
        Assert.DoesNotContain("CLASSES", why);   // 성공한 표는 사유에 섞이지 않는다
        Assert.Contains("롤백", why);
    }

    [Fact]
    public void Every_failed_table_is_listed()
    {
        var a = new TableResult { Source = "A_TBL" }; a.RecordTableFailure("x");
        var b = new TableResult { Source = "B_TBL" }; b.RecordTableFailure("y");
        var report = new MigrationReport();
        report.Tables.Add(a);
        report.Tables.Add(b);

        var why = DbToDbExecutor.CommitBlockReason(report)!;

        Assert.Contains("A_TBL", why);
        Assert.Contains("B_TBL", why);
        Assert.Contains("2개", why);
    }

    // ── 2. 전량 재구축은 소스의 일부만 채우는 옵션과 함께 쓸 수 없다 ─────────────────
    private const string LocalConn = "Server=localhost;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;";

    private static DbToDbOptions Rebuild(IReadOnlyCollection<long>? classFilter = null, int maxRows = 0) => new()
    {
        RebuildTargets = true,
        TargetConnStr = LocalConn,
        RebuildConfirmDatabase = "NAIMS2_MigTest_X",
        ClassFilter = classFilter ?? Array.Empty<long>(),
        MaxRowsPerTable = maxRows,
    };

    [Fact]
    public void Rebuild_with_no_partial_options_still_passes()
    {
        Assert.Null(Rebuild().RebuildBlockReason());
    }

    [Fact]
    public void Rebuild_is_refused_together_with_a_class_filter()
    {
        var why = Rebuild(classFilter: new long[] { 1 }).RebuildBlockReason();
        Assert.NotNull(why);
        Assert.Contains("CLASS", why);
    }

    [Fact]
    public void Rebuild_is_refused_together_with_a_row_limit()
    {
        var why = Rebuild(maxRows: 100).RebuildBlockReason();
        Assert.NotNull(why);
        Assert.Contains("행 수 제한", why);
    }

    [Fact]
    public void Partial_options_without_rebuild_are_untouched()
    {
        // 재구축이 아니면 이 규칙은 관여하지 않는다 — 클래스 필터·행 제한은 멱등 모드의 정상 옵션이다.
        var o = new DbToDbOptions { ClassFilter = new long[] { 1 }, MaxRowsPerTable = 10 };
        Assert.Null(o.RebuildBlockReason());
    }

    // ── 4. 승인한 타겟과 실제로 쓰일 타겟이 같은지 ─────────────────────────────────
    [Fact]
    public void The_same_server_and_database_are_the_same_target_whatever_the_credentials()
    {
        Assert.True(DbToDbOptions.SameTarget(
            "Server=localhost;Database=NAIMS2_MigTest_X;Trusted_Connection=yes;",
            "Data Source=LOCALHOST;Initial Catalog=naims2_migtest_x;User ID=sa;Password=p;Encrypt=false;"));
    }

    [Theory]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_X;", "Server=localhost;Database=NAIMS2_MigTest_Y;")]
    [InlineData("Server=localhost;Database=NAIMS2_MigTest_X;", "Server=otherhost;Database=NAIMS2_MigTest_X;")]
    public void A_different_database_or_server_is_a_different_target(string a, string b)
    {
        Assert.False(DbToDbOptions.SameTarget(a, b));
    }

    // ── 5. 비어 있는 소스 지문은 「일치」가 아니라 측정 불능이다 ─────────────────────
    [Fact]
    public void An_empty_fingerprint_cannot_be_compared()
    {
        var full = new SourceFingerprint();
        full.Tables["CLASSES"] = "10/1/10";
        var empty = new SourceFingerprint();

        Assert.False(SourceFingerprint.CanCompare(empty, full));
        Assert.False(SourceFingerprint.CanCompare(full, empty));
        Assert.False(SourceFingerprint.CanCompare(empty, new SourceFingerprint()));
        Assert.False(SourceFingerprint.CanCompare(null, full));
        Assert.True(SourceFingerprint.CanCompare(full, full));
        // Diff 는 빈 지문끼리 「차이 없음」을 돌려준다 — 그래서 CanCompare 가 따로 필요하다.
        Assert.Empty(empty.Diff(new SourceFingerprint()));
    }

    [Fact]
    public void Abort_reasons_are_empty_only_for_a_real_match()
    {
        var a = new SourceFingerprint(); a.Tables["CLASSES"] = "10/1/10";
        var same = new SourceFingerprint(); same.Tables["CLASSES"] = "10/1/10";
        var changed = new SourceFingerprint(); changed.Tables["CLASSES"] = "11/1/11";

        Assert.Empty(SourceFingerprint.AbortReasons(a, same));                              // 진짜 일치
        Assert.Contains("CLASSES", Assert.Single(SourceFingerprint.AbortReasons(a, changed))); // 변경
        Assert.Single(SourceFingerprint.AbortReasons(new SourceFingerprint(), new SourceFingerprint())); // 둘 다 비면 측정 불능
        Assert.Single(SourceFingerprint.AbortReasons(null, a));                             // Trial 지문 없음
    }

    [Fact]
    public void The_unverifiable_reason_names_both_counts_and_is_null_when_comparable()
    {
        var full = new SourceFingerprint();
        full.Tables["CLASSES"] = "10/1/10";

        Assert.Null(SourceFingerprint.UnverifiableReason(full, full));

        var why = SourceFingerprint.UnverifiableReason(new SourceFingerprint(), full);
        Assert.NotNull(why);
        Assert.Contains("0개", why);
        Assert.Contains("1개", why);
        Assert.NotNull(SourceFingerprint.UnverifiableReason(null, full));
    }

    // ── 7. 산출 자식행 실패는 표본 상한과 무관하게 센다 ───────────────────────────
    [Fact]
    public void Derived_child_failures_show_in_the_summary_only_when_there_are_some()
    {
        var t = new TableResult { Source = "AI_SNIPPET", Target = "STD_AI_SNIPPET", Inserted = 10 };
        Assert.DoesNotContain("산출자식 실패", t.Summary);
        t.DerivedChildFailures = 25;   // 오류 표본 상한(20)을 넘는 수도 그대로 센다
        Assert.Contains("산출자식 실패 25", t.Summary);
    }

    // ── ToLong: 읽을 수 없는 값을 0 으로 삼키지 않는다(12-09 승인 항목) ─────────────────
    [Fact]
    public void ToLong_reads_null_as_zero_because_null_means_no_parent()
    {
        Assert.Equal(0, ClassScopeResolver.ToLong(null, "T.C"));
        Assert.Equal(0, ClassScopeResolver.ToLong(DBNull.Value, "T.C"));
    }

    [Fact]
    public void ToLong_reads_the_numeric_shapes_the_drivers_return()
    {
        Assert.Equal(5, ClassScopeResolver.ToLong(5L, "T.C"));
        Assert.Equal(5, ClassScopeResolver.ToLong(5, "T.C"));
        Assert.Equal(5, ClassScopeResolver.ToLong(5m, "T.C"));       // Oracle NUMBER 는 decimal 로 온다
        Assert.Equal(7, ClassScopeResolver.ToLong("7", "T.C"));
        Assert.Equal(12, ClassScopeResolver.ToLong(12.0m, "T.C"));
        Assert.Equal(0, ClassScopeResolver.ToLong(0, "T.C"));        // 진짜 0 은 그대로 0
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1.5.2")]
    [InlineData("")]
    public void ToLong_does_not_turn_unreadable_text_into_the_zero_sentinel(string bad)
    {
        var ex = Assert.Throws<InvalidDataException>(() => ClassScopeResolver.ToLong(bad, "SIGNATURES.CLASS_ID"));
        Assert.Contains("SIGNATURES.CLASS_ID", ex.Message);
    }

    [Fact]
    public void ToLong_reports_overflow_with_the_column_instead_of_returning_zero()
    {
        var ex = Assert.Throws<InvalidDataException>(() => ClassScopeResolver.ToLong(decimal.MaxValue, "VESSEL.ID"));
        Assert.Contains("VESSEL.ID", ex.Message);
        Assert.IsType<OverflowException>(ex.InnerException);
    }

    // ── 10. 로컬 설정·접속 목록은 원자적으로 저장한다 ───────────────────────────────
    [Fact]
    public void Atomic_write_creates_the_folder_and_leaves_no_temp_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "naims_atomic_" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "sub", "settings.json");
        try
        {
            AtomicFile.WriteAllText(path, "{\"a\":1}");

            Assert.Equal("{\"a\":1}", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Atomic_write_replaces_an_existing_file_completely()
    {
        var dir = Path.Combine(Path.GetTempPath(), "naims_atomic_" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "vault.json");
        try
        {
            AtomicFile.WriteAllText(path, new string('x', 5000));   // 긴 옛 내용
            AtomicFile.WriteAllText(path, "short");                  // 짧은 새 내용 — 옛 꼬리가 남으면 안 된다

            Assert.Equal("short", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Quarantine_moves_a_broken_file_aside_keeping_its_content()
    {
        var dir = Path.Combine(Path.GetTempPath(), "naims_atomic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "vault.json");
        try
        {
            File.WriteAllText(path, "{ broken json");

            var moved = AtomicFile.Quarantine(path);

            Assert.NotNull(moved);
            Assert.False(File.Exists(path));                       // 다음 저장이 덮어쓸 자리가 비워진다
            Assert.Equal("{ broken json", File.ReadAllText(moved!)); // 내용은 보존된다
            Assert.Contains(".broken_", moved);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Quarantine_of_a_missing_file_does_not_throw()
    {
        var path = Path.Combine(Path.GetTempPath(), "naims_nope_" + Guid.NewGuid().ToString("N") + ".json");
        Assert.Null(AtomicFile.Quarantine(path));
    }

    [Fact]
    public void A_failed_atomic_write_leaves_the_previous_file_intact_and_no_temp_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "naims_atomic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "vault.json");
        try
        {
            AtomicFile.WriteAllText(path, "old-good-content");
            // 대상 파일을 열어 잠가 교체(Move)를 실패시킨다 — 쓰다 죽은 것과 같은 상황.
            using (var hold = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                // 잠긴 파일을 덮어쓰는 Move 는 Windows 에서 UnauthorizedAccessException(다른 환경에선 IOException) 이다 — 어느 쪽이든 실패여야 한다.
                var ex = Assert.ThrowsAny<Exception>(() => AtomicFile.WriteAllText(path, "new-content"));
                Assert.True(ex is IOException or UnauthorizedAccessException, $"예상 밖 예외 형식: {ex.GetType().Name}");
            }

            Assert.Equal("old-good-content", File.ReadAllText(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}
