using System.IO;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 실행 로그 싱크. 백그라운드 스레드가 쓰는 줄이 하나도 유실되지 않고(파일·화면 큐 모두) 순서가 유지되는지,
/// 화면 전용 줄이 파일에 새지 않는지, 파일 열기 실패가 실행을 멈추지 않는지를 고정한다.
/// 로그 파일 경로가 고정(bin\logs\dbtodb_last.log)이라 파일을 쓰는 시험은 한 컬렉션으로 직렬화한다.
/// </summary>
[Collection("RunLogFile")]
public sealed class RunLogSinkTests
{
    [Fact]
    public void Drain_returns_null_when_empty_and_all_lines_in_order_otherwise_then_empties()
    {
        var sink = new RunLogSink();
        Assert.Null(sink.Drain());

        sink.Line("하나");
        sink.ScreenOnly("둘");
        sink.Line("셋");

        Assert.Equal("하나\r\n둘\r\n셋\r\n", sink.Drain());
        Assert.Null(sink.Drain());
    }

    [Fact]
    public void Clear_empties_the_queue_and_raises_Cleared_once()
    {
        var sink = new RunLogSink();
        int cleared = 0;
        sink.Cleared += (_, _) => cleared++;
        sink.Line("a");
        sink.Clear();

        Assert.Null(sink.Drain());
        Assert.Equal(1, cleared);
    }

    [Fact]
    public void Concurrent_writers_lose_no_lines_in_the_queue()
    {
        var sink = new RunLogSink();
        const int Threads = 8, PerThread = 500;
        Parallel.For(0, Threads, t => { for (int i = 0; i < PerThread; i++) sink.Line($"t{t}-{i}"); });

        var text = sink.Drain() ?? "";
        var lines = text.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Threads * PerThread, lines.Length);
        Assert.Equal(Threads * PerThread, lines.Distinct().Count());
        // 한 스레드 안의 순서는 유지된다.
        for (int t = 0; t < Threads; t++)
        {
            var mine = lines.Where(l => l.StartsWith($"t{t}-", StringComparison.Ordinal)).Select(l => int.Parse(l[(l.IndexOf('-') + 1)..])).ToList();
            Assert.Equal(mine.OrderBy(x => x), mine);
        }
    }

    [Fact]
    public void File_gets_Line_but_not_ScreenOnly_and_the_stamped_copy_is_kept()
    {
        var sink = new RunLogSink();
        var label = "시험_" + Guid.NewGuid().ToString("N")[..8];
        sink.StartFile(label);
        sink.Line("파일에 남는 줄");
        sink.ScreenOnly("화면에만 보이는 줄");
        sink.EndFile(label);

        var copies = Directory.GetFiles(RunLogSink.LogDir, $"dbtodb_*_{label}.log");
        try
        {
            var copy = Assert.Single(copies);
            var text = File.ReadAllText(copy);
            Assert.Contains("파일에 남는 줄", text);
            Assert.DoesNotContain("화면에만 보이는 줄", text);
            Assert.StartsWith("# " + label, text);
        }
        finally { foreach (var c in copies) File.Delete(c); }
    }

    [Fact]
    public void Writing_after_EndFile_does_not_throw_and_still_queues_for_the_screen()
    {
        var sink = new RunLogSink();
        sink.StartFile("종료후쓰기");
        sink.EndFile();
        sink.Line("늦게 온 줄");   // 백그라운드 스레드가 종료 직후 쓰는 경우
        Assert.Contains("늦게 온 줄", sink.Drain());
    }

    [Fact]
    public void EndFile_without_StartFile_is_a_no_op()
    {
        new RunLogSink().EndFile("없음");
        Assert.Empty(Directory.Exists(RunLogSink.LogDir) ? Directory.GetFiles(RunLogSink.LogDir, "dbtodb_*_없음.log") : []);
    }
}
