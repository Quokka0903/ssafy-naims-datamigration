using System.Data;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 테이블의 동반 파일을 DB ↔ 디스크 양방향으로 대조한다: DB 레코드가 참조하는 파일이 폴더에 있는지,
/// (선택 시) 폴더에만 있고 DB 가 참조하지 않는 고아 파일은 무엇인지.
/// </summary>
public static class SnippetFileAudit
{
    /// <summary>스키마에서 ID 컬럼(첫 컬럼)과 파일명 컬럼(*FILENAME)을 찾는다.</summary>
    public static (string IdColumn, List<string> NameColumns) FindColumns(IReadOnlyList<ColumnInfo> cols)
    {
        var idCol = cols.Count > 0 ? cols[0].Name : "";
        var nameCols = cols.Where(c => c.Name.EndsWith("FILENAME", StringComparison.OrdinalIgnoreCase))
                           .Select(c => c.Name).ToList();
        return (idCol, nameCols);
    }

    /// <summary>레코드가 참조하는 파일을 하나씩 확인하고, 필요하면 고아 파일을 덧붙인다(파일시스템 탐색 — 백그라운드에서 부른다).</summary>
    public static List<SnippetFileRow> Probe(
        DataTable dt, string idCol, IReadOnlyList<string> nameCols, SnippetFileResolver resolver, bool includeOrphans)
    {
        var list = new List<SnippetFileRow>();
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (DataRow r in dt.Rows)
        {
            var id = dt.Columns.Contains(idCol) ? r[idCol]?.ToString() ?? "" : "";
            foreach (var nc in nameCols)
            {
                if (!dt.Columns.Contains(nc)) continue;
                var raw = r[nc]?.ToString()?.Trim();
                if (string.IsNullOrEmpty(raw)) continue;

                referenced.Add(raw);
                list.Add(SnippetFileRow.Probe(id, KindOf(nc), raw, resolver));
            }
        }

        // 디스크(1순위 폴더)에만 있고 DB가 참조하지 않는 파일
        if (includeOrphans && resolver.PrimaryRoot is { } pr)
        {
            var idx = resolver.GetIndex(pr.Path);
            foreach (var path in idx.PathsExcept(referenced))
                list.Add(SnippetFileRow.Orphan(path, pr.Label));
        }
        return list;
    }

    /// <summary>파일명 컬럼 이름으로 파일 종류를 정한다.</summary>
    private static string KindOf(string column) =>
        column.Contains("GRAM", StringComparison.OrdinalIgnoreCase) ? "GRAM"
        : column.Contains("FLAG", StringComparison.OrdinalIgnoreCase) ? "FLAG"
        : column.Contains("IMG", StringComparison.OrdinalIgnoreCase) ? "IMAGE"
        : "AUDIO";

    /// <summary>존재/누락/고아 개수 · 찾은 폴더 분포 · 확보 용량을 한 줄로 요약한다.</summary>
    public static string Summarize(IReadOnlyList<SnippetFileRow> rows, bool includeOrphans)
    {
        int found   = rows.Count(f => f.State == FileState.Found);
        int missing = rows.Count(f => f.State == FileState.Missing);
        int orphan  = rows.Count(f => f.State == FileState.Orphan);
        long total  = rows.Where(f => f.State == FileState.Found).Sum(f => f.SizeBytes);

        var msg = $"DB 참조 {found + missing}개 → 존재 {found} · 누락 {missing}";

        // 어느 순위에서 찾았는지 분포를 덧붙인다.
        var bySource = rows.Where(f => f.State == FileState.Found && !string.IsNullOrEmpty(f.SourceLabel))
                           .GroupBy(f => f.SourceLabel)
                           .OrderBy(g => g.Key)
                           .Select(g => $"{g.Key} {g.Count()}")
                           .ToList();
        if (bySource.Count > 0) msg += $" ({string.Join(", ", bySource)})";

        if (includeOrphans) msg += $" | 고아 {orphan}";
        msg += $" · 확보 용량 {total / 1024.0 / 1024:F1} MB";
        if (found == 0 && missing > 0) msg += "   ← 폴더 경로를 확인하세요.";
        return msg;
    }
}
