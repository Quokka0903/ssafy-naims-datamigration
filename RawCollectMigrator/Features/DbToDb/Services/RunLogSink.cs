using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:로그배치] 줄마다 동기 Dispatcher.Invoke 하면 대량 로그에서 UI가 멎는다 —
// 백그라운드는 큐에만 넣고(파일은 그 자리에서 기록), 화면은 주기적으로 한 번에 꺼내 간다.
/// <summary>
/// DB→DB 실행 로그. 어느 스레드에서든 <see cref="Line"/> 으로 넣으면 파일에는 즉시 쓰고,
/// 화면 반영분은 큐에 모아 두었다가 화면이 <see cref="Drain"/> 으로 한 번에 가져간다.
/// </summary>
public sealed class RunLogSink
{
    /// <summary>큐 · 파일 기록기를 함께 보호하는 락.</summary>
    private readonly object _lock = new();
    /// <summary>화면 반영 대기 중인 로그 줄.</summary>
    private readonly Queue<string> _queue = new();
    /// <summary>실행 로그 파일 기록기. 실행 1회당 하나, 화면 로그와 같은 내용을 남긴다.</summary>
    private StreamWriter? _writer;

    /// <summary>화면 로그창을 비우라는 요청(실행 시작 시 이전 실행 잔여 줄 제거).</summary>
    public event EventHandler? Cleared;

    /// <summary>실행 로그를 담는 폴더 (exe 옆 logs\).</summary>
    public static string LogDir => Path.Combine(AppContext.BaseDirectory, "logs");

    // [NAIMS-ISSUE:RUN-LOG-FILE] DB→DB 실행 로그 위치(exe\logs)
    /// <summary>가장 최근 실행 로그. 경로가 고정이라 매번 찾을 필요가 없다.</summary>
    public static string LastLogPath => Path.Combine(LogDir, "dbtodb_last.log");

    /// <summary>
    /// 한 줄 기록. 파일은 호출 스레드(백그라운드)에서 즉시 쓰고, 화면 반영은 큐에만 넣는다.
    /// </summary>
    public void Line(string s)
    {
        lock (_lock)
        {
            _queue.Enqueue(s);
            try { _writer?.WriteLine(s); } catch { /* 파일 오류로 실행을 멈추지 않는다 */ }
        }
    }

    /// <summary>화면에만 보일 줄(파일에는 남기지 않는다).</summary>
    public void ScreenOnly(string s)
    {
        lock (_lock) _queue.Enqueue(s);
    }

    /// <summary>쌓인 줄을 한 번에 꺼낸다. 없으면 null.</summary>
    public string? Drain()
    {
        lock (_lock)
        {
            if (_queue.Count == 0) return null;
            var sb = new StringBuilder();
            while (_queue.Count > 0) sb.Append(_queue.Dequeue()).Append("\r\n");
            return sb.ToString();
        }
    }

    /// <summary>대기 큐를 비우고 화면 로그창도 비우게 한다.</summary>
    public void Clear()
    {
        lock (_lock) _queue.Clear();
        Cleared?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 실행 시작 시 로그 파일을 연다. 고정 경로(dbtodb_last.log)는 매번 덮어쓰고,
    /// 시각이 박힌 사본은 <see cref="EndFile"/> 에서 남긴다.
    /// </summary>
    public void StartFile(string label)
    {
        EndFile();
        try
        {
            Directory.CreateDirectory(LogDir);
            var w = new StreamWriter(LastLogPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            w.WriteLine($"# {label} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            lock (_lock) _writer = w;   // 백그라운드 Line 과 경합 방지
            ScreenOnly($"[로그 파일] {LastLogPath}");
        }
        catch (Exception ex)
        {
            lock (_lock) _writer = null;
            ScreenOnly($"[로그 파일] 기록 불가 — {ex.Message}");
        }
    }

    /// <summary>실행 종료 시 파일을 닫고, label 이 있으면 시각이 박힌 사본을 보관한다.</summary>
    public void EndFile(string? label = null)
    {
        StreamWriter? w;
        lock (_lock)   // 백그라운드 Line 이 Dispose 된 writer 를 만지지 않게 한다
        {
            w = _writer;
            _writer = null;
        }
        if (w == null) return;
        try
        {
            w.Flush();
            w.Dispose();
            if (label != null)
            {
                var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                File.Copy(LastLogPath, Path.Combine(LogDir, $"dbtodb_{stamp}_{label}.log"), overwrite: true);
            }
        }
        catch { /* 로그 보관 실패가 이관을 막을 이유는 없다 */ }
    }
}
