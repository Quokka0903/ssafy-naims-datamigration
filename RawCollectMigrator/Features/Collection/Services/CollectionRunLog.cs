using System.IO;
using System.Text;
using RawCollectMigrator.Features.Collection.Models;

namespace RawCollectMigrator.Features.Collection.Services;

/// <summary>수집 원음 실행이 어떻게 끝났는가 — 로그 머리에 적힌다.</summary>
public enum CollectionRunOutcome
{
    /// <summary>끝까지 돌았다(행마다 성공·실패·건너뜀은 따로 적힌다).</summary>
    Completed,
    /// <summary>사용자가 취소했다 — 아직 처리하지 못한 행은 「미처리」로 센다.</summary>
    Cancelled,
    /// <summary>실행 전체가 예외로 멈췄다 — 사유는 detail 에 적힌다.</summary>
    Failed,
}

/// <summary>
/// 수집 원음 이관 · 시험 실행 결과를 logs/collection_last.log 와 시각 붙은 사본으로 남긴다.
/// DbToDb(RunLogSink)·ExtractRaw(ExtractRunLog)와 같은 방식이다. 다른 점 하나:
/// <b>취소·예외로 끝난 실행도</b> 남긴다 — 이 둘은 화면 문구(ProgressText)로만 알려지고 사라져,
/// 밤새 돌린 실행이 중간에 멈췄는지 아침에 로그만 보고는 알 수 없었다.
/// 로그 쓰기 실패는 이관을 막지 않는다.
/// </summary>
public static class CollectionRunLog
{
    /// <summary>exe 옆 logs 폴더에 쓴다. 쓴 마지막 로그 경로(실패하면 null).</summary>
    public static string? Write(string label, IReadOnlyList<CollectionRow> rows,
        CollectionRunOutcome outcome, string? detail = null)
        => WriteTo(Path.Combine(AppContext.BaseDirectory, "logs"), label, rows, outcome, detail, DateTime.Now);

    /// <summary>지정한 폴더에 쓴다(시험용으로 폴더·시각을 받는다).</summary>
    public static string? WriteTo(string dir, string label, IReadOnlyList<CollectionRow> rows,
        CollectionRunOutcome outcome, string? detail, DateTime now)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var last = Path.Combine(dir, "collection_last.log");
            File.WriteAllText(last, BuildText(label, rows, outcome, detail, now), new UTF8Encoding(false));

            var tag = label.Contains("시험") ? "dryrun" : "commit";
            File.Copy(last, Path.Combine(dir, $"collection_{now:yyyyMMdd_HHmmss}_{tag}.log"), true);
            return last;
        }
        catch
        {
            return null;   // 로그 실패가 이관을 막지 않는다
        }
    }

    /// <summary>로그 본문. 파일을 쓰지 않으므로 그대로 시험할 수 있다.</summary>
    public static string BuildText(string label, IReadOnlyList<CollectionRow> rows,
        CollectionRunOutcome outcome, string? detail, DateTime now)
    {
        int ok = rows.Count(r => r.Status is "완료" or "시험완료");
        int fail = rows.Count(r => r.Status == "실패");
        int skipped = rows.Count(r => r.Status == "건너뜀");
        int pending = rows.Count - ok - fail - skipped;   // 대기·진행 중 상태로 남은 행 = 처리하지 못한 것

        var sb = new StringBuilder();
        sb.AppendLine($"# 수집 원음 {label} — {now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"대상 {rows.Count}건");
        foreach (var r in rows)
        {
            sb.Append($"  [{r.Status}] {r.MissionName}");
            if (r.InsertedCollectSigId is { } id)
                sb.Append($" → COLLECT_SIG_ID={id} (supp {r.InsertedSupplementCount} / schannel {r.InsertedSchannelCount})");
            if (!string.IsNullOrEmpty(r.ErrorMessage)) sb.Append($"  ↳ {r.ErrorMessage}");
            sb.AppendLine();
        }

        sb.AppendLine(outcome switch
        {
            CollectionRunOutcome.Cancelled => $"취소됨 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped} / 미처리 {pending}  [{label}]",
            CollectionRunOutcome.Failed => $"오류로 중단 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped} / 미처리 {pending}  [{label}]"
                                           + (string.IsNullOrEmpty(detail) ? "" : $"\n  ↳ {detail}"),
            _ => $"완료 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped}  [{label}]",
        });
        return sb.ToString();
    }
}
