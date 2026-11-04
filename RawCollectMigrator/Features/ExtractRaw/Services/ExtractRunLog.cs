using System.IO;
using System.Text;
using RawCollectMigrator.Features.ExtractRaw.Models;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>발췌 원음 이관 · 시험 실행 결과를 logs/extract_last.log 와 시각 붙은 사본으로 남긴다.</summary>
public static class ExtractRunLog
{
    public static void Write(string label, IReadOnlyList<ExtractItem> items, int ok, int fail, int skipped)
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(dir);
            var last = Path.Combine(dir, "extract_last.log");
            var sb = new StringBuilder();
            sb.AppendLine($"# 발췌 원음 {label} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"대상 {items.Count}건  (협대역 {items.Count(i => i.Kind == ExtractKind.NarrowBand)} / " +
                          $"단주기 {items.Count(i => i.Kind == ExtractKind.ShortPeriod)})");
            foreach (var it in items) AppendItem(sb, it);
            sb.AppendLine($"완료 — 성공 {ok} / 실패 {fail} / 건너뜀 {skipped}  [{label}]");
            File.WriteAllText(last, sb.ToString(), new UTF8Encoding(false));

            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var tag = label.Contains("시험") ? "dryrun" : "commit";
            File.Copy(last, Path.Combine(dir, $"extract_{stamp}_{tag}.log"), true);
        }
        catch { /* 로그 실패가 이관을 막지 않는다 */ }
    }

    private static void AppendItem(StringBuilder sb, ExtractItem it)
    {
        sb.Append($"  [{it.MigStatus}] {it.KindText} {it.ItemName}");
        if (it.MigSigId is { } sid) sb.Append($" → SIG_ID={sid}");
        if (it.MigDataStoreCount > 0 || it.MigSupplementCount > 0 || it.MigDetailCount > 0)
            sb.Append($" (store {it.MigDataStoreCount} / supp {it.MigSupplementCount} / detail {it.MigDetailCount})");
        // 단주기는 "어느 인덱스 파일을 실제로 썼는지"를 남긴다 — SPSlist 우선 규칙이
        // 적용됐는지, .lst 로 내려갔다면 왜인지를 로그만 보고 확인할 수 있어야 한다.
        if (!string.IsNullOrEmpty(it.MigEventSource)) sb.Append($"  ↳ 원천 {it.MigEventSource}");
        // RECORDING_* 를 DMF 로 채웠는지 .alg/폴더명으로 채웠는지 — 있는 DMF 를 흘리지 않았음을
        // 로그만 보고 확인할 수 있어야 한다([NAIMS-ISSUE:DMF-METADATA]).
        if (!string.IsNullOrEmpty(it.MigMetaSource)) sb.Append($"  ↳ 메타 {it.MigMetaSource}");
        if (!string.IsNullOrEmpty(it.MigError)) sb.Append($"  ↳ {it.MigError}");
        sb.AppendLine();
    }
}
