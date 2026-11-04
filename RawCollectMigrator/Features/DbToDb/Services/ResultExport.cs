using System.Data;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.DbToDb.Views;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>결과 창의 표를 파일로 쓴다(엑셀이 한글을 깨뜨리지 않도록 UTF-8 BOM).</summary>
public static class ResultExport
{
    /// <summary>이관 요약을 CSV 로 쓴다.</summary>
    public static void WriteOverviewCsv(string path, IEnumerable<OverviewRow> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("상태,소스 테이블,타겟 테이블,소스,적재,재사용,건너뜀,산출자식,오류,이관 후 타겟,검산");
        foreach (var r in rows)
            sb.AppendLine(string.Join(",", new[]
            {
                r.StateText, r.Source, r.Target, r.SourceRows.ToString(), r.Inserted.ToString(),
                r.Reused.ToString(), r.Skipped.ToString(), r.Derived.ToString(), r.Errors.ToString(),
                r.TargetNow, r.CheckText,
            }.Select(Csv)));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>
    /// 레코드 매칭표를 TSV 로 쓴다(보이는 행만 — 필터 적용 상태 그대로).
    /// 셀 색칠용 숨은 표시 컬럼은 저장하지 않는다 — 화면 사정이지 자료가 아니다.
    /// </summary>
    public static void WriteMatchTsv(string path, DataView view)
    {
        var dt = view.Table!;
        var cols = dt.Columns.Cast<DataColumn>()
            .Where(c => c.ColumnName != RecordMatchBuilder.ColDiffCells).ToList();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join("\t", cols.Select(c => c.ColumnName)));
        foreach (DataRowView v in view)
            sb.AppendLine(string.Join("\t", cols.Select(c => Tsv(v[c.ColumnName]))));
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    private static string Csv(string? v)
    {
        v ??= "";
        return v.Contains(',') || v.Contains('"') || v.Contains('\n')
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
    }

    private static string Tsv(object? v) =>
        (Convert.ToString(v) ?? "").Replace('\t', ' ').Replace("\r", "").Replace('\n', ' ');
}
