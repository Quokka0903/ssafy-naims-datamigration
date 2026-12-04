using System;
using System.Collections.Generic;
using System.IO;
using RawCollectMigrator.Features.Collection.Models;
using RawCollectMigrator.Features.Collection.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 수집 원음 실행 로그(CollectionRunLog). DB 없이 본문 조립과 파일 쓰기를 확인한다.
/// 핵심은 취소·예외로 끝난 실행도 로그에 남고, 처리하지 못한 행이 「미처리」로 세어지는 것이다.
/// </summary>
public sealed class CollectionRunLogTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 13, 5, 9);

    private static CollectionRow Row(string name, string status, int? sigId = null, string error = "")
    {
        var r = new CollectionRow { MissionName = name, WavCount = 2 };
        r.Status = status;
        r.ErrorMessage = error;
        if (sigId is { } id) { r.InsertedCollectSigId = id; r.InsertedSupplementCount = 1; r.InsertedSchannelCount = 2; }
        return r;
    }

    [Fact]
    public void Completed_counts_success_fail_skipped_and_lists_every_row()
    {
        var rows = new List<CollectionRow>
        {
            Row("MSN_A", "완료", 11),
            Row("MSN_B", "실패", error: "FK 위반"),
            Row("MSN_C", "건너뜀"),
            Row("MSN_D", "시험완료", 14),
        };

        var text = CollectionRunLog.BuildText("마이그레이션", rows, CollectionRunOutcome.Completed, null, Now);

        Assert.Contains("# 수집 원음 마이그레이션 — 2026-12-04 13:05:09", text);
        Assert.Contains("대상 4건", text);
        Assert.Contains("[완료] MSN_A → COLLECT_SIG_ID=11 (supp 1 / schannel 2)", text);
        Assert.Contains("[실패] MSN_B  ↳ FK 위반", text);
        Assert.Contains("완료 — 성공 2 / 실패 1 / 건너뜀 1  [마이그레이션]", text);
        Assert.DoesNotContain("미처리", text);
    }

    [Fact]
    public void Cancelled_run_reports_unprocessed_rows()
    {
        var rows = new List<CollectionRow>
        {
            Row("MSN_A", "완료", 11),
            Row("MSN_B", "대기"),
            Row("MSN_C", "대기"),
        };

        var text = CollectionRunLog.BuildText("마이그레이션", rows, CollectionRunOutcome.Cancelled, null, Now);

        Assert.Contains("취소됨 — 성공 1 / 실패 0 / 건너뜀 0 / 미처리 2  [마이그레이션]", text);
        Assert.DoesNotContain("완료 — 성공", text);   // 정상 종료 문구로 오인되면 안 된다
    }

    [Fact]
    public void Failed_run_keeps_the_exception_message()
    {
        var rows = new List<CollectionRow> { Row("MSN_A", "대기") };

        var text = CollectionRunLog.BuildText("시험 실행", rows, CollectionRunOutcome.Failed, "연결이 끊겼습니다", Now);

        Assert.Contains("오류로 중단 — 성공 0 / 실패 0 / 건너뜀 0 / 미처리 1  [시험 실행]", text);
        Assert.Contains("↳ 연결이 끊겼습니다", text);
    }

    [Theory]
    [InlineData("시험 실행", "dryrun")]
    [InlineData("마이그레이션", "commit")]
    public void WriteTo_creates_last_log_and_a_stamped_copy(string label, string tag)
    {
        var dir = Path.Combine(Path.GetTempPath(), "rcm_collog_" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = CollectionRunLog.WriteTo(dir, label, new List<CollectionRow> { Row("MSN_A", "완료", 11) },
                CollectionRunOutcome.Completed, null, Now);

            Assert.Equal(Path.Combine(dir, "collection_last.log"), path);
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(Path.Combine(dir, $"collection_20261204_130509_{tag}.log")));
            Assert.Contains("MSN_A", File.ReadAllText(path));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void WriteTo_returns_null_instead_of_throwing_when_the_folder_cannot_be_made()
    {
        // 폴더 자리에 같은 이름의 파일이 있으면 CreateDirectory 가 실패한다 — 로그 실패가 이관을 막으면 안 된다.
        var blocker = Path.Combine(Path.GetTempPath(), "rcm_collog_block_" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "x");
        try
        {
            var path = CollectionRunLog.WriteTo(Path.Combine(blocker, "logs"), "마이그레이션",
                new List<CollectionRow>(), CollectionRunOutcome.Completed, null, Now);
            Assert.Null(path);
        }
        finally
        {
            File.Delete(blocker);
        }
    }
}
