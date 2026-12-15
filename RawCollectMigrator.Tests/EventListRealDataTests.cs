using System.IO;
using System.Linq;
using RawCollectMigrator.Features.ExtractRaw.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 이벤트리스트.lst 를 NAIMS1 실자료로 읽는다(2차 시험 때 문제였던 항목).
/// 자료는 저장소에 넣지 않는다 — NAIMS1_REF_ROOT(기본 D:\NAIMS1_Ref)에 있을 때만 돌고 없으면 건너뛴다.
/// </summary>
public sealed class EventListRealDataTests
{
    private static string SsRoot => Path.Combine(
        Environment.GetEnvironmentVariable("NAIMS1_REF_ROOT") ?? @"D:\NAIMS1_Ref",
        "D드라이브 루트에 복사", "USPASK_DATA", "단주기원음자료");

    private static string[] RealLists()
    {
        Skip.IfNot(Directory.Exists(SsRoot), "NAIMS1 실자료 없음 — " + SsRoot);
        var files = Directory.GetFiles(SsRoot, "이벤트리스트.lst", SearchOption.AllDirectories);
        Skip.If(files.Length == 0, "이벤트리스트.lst 없음");
        return files;
    }

    /// <summary>실파일은 헤더 없이 이벤트 수로 시작한다. 선언한 수만큼 이벤트와 세그먼트가 읽혀야 하고 오류가 없어야 한다.</summary>
    [SkippableFact]
    public void Real_event_lists_parse_without_error_and_match_declared_counts()
    {
        foreach (var path in RealLists())
        {
            var (_, events, error) = EventListReader.Read(path);

            Assert.True(error == null, $"{path}: {error}");

            // 첫 줄(앞 공백 포함) = 선언된 이벤트 수
            var declared = long.Parse(File.ReadLines(path, System.Text.Encoding.GetEncoding(949)).First().Trim());
            Assert.Equal(declared, events.Count);
            Assert.All(events, e =>
            {
                Assert.True(e.EventID > 0);
                Assert.True(e.EndTime >= e.StartTime);
                Assert.Equal(e.SegmentCount, e.Segments.Count);
                Assert.All(e.Segments, s => Assert.True(s.EndTime >= s.StartTime));
            });
        }
    }

    /// <summary>TR 이벤트의 세그먼트는 종류 TR(2)로 읽히고, 뒤따르는 패턴값·프레임 블록이 다음 이벤트를 밀어내지 않는다.</summary>
    [SkippableFact]
    public void Real_tr_events_keep_event_alignment_after_frame_blocks()
    {
        var path = RealLists()[0];
        var (_, events, error) = EventListReader.Read(path);

        Assert.Null(error);
        Assert.NotEmpty(events);
        Assert.All(events.Where(e => e.DetectingType == "TR"),
            e => Assert.All(e.Segments, s => Assert.Equal(2, s.DetectingType)));
        // 이벤트 번호는 파일 순서대로 1 부터 증가한다 — 블록 해석이 어긋나면 번호가 깨진다.
        Assert.Equal(Enumerable.Range(1, events.Count).Select(i => (long)i), events.Select(e => e.EventID));
    }
}
