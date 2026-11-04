using System.Data;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>고아 레코드 해결 창이 쓰는 DB 읽기: 부모 후보 목록과 고아 행의 소스 요약.</summary>
public sealed class OrphanCandidateLoader
{
    private readonly DbToDbOptions _opt;

    /// <param name="opt">소스 · 타겟 접속 정보.</param>
    public OrphanCandidateLoader(DbToDbOptions opt) => _opt = opt;

    /// <summary>
    /// 부모 후보 목록을 만든다. 맨 앞은 항상 '버림'(RECORD_ID=0) — 기본값이 되도록.
    /// 이름 컬럼이 있으면 "이름 (#RECORD_ID)" 로 보여 사람이 고를 수 있게 한다.
    /// </summary>
    public async Task<List<ParentChoice>> BuildCandidatesAsync(string parentTargetTable)
    {
        var list = new List<ParentChoice> { new() { RecordId = 0, Label = "— 버림 (이관하지 않음) —" } };
        if (parentTargetTable.Length == 0) return list;

        try
        {
            var cols = await TableInspector.GetColumnsAsync(
                DbProviderKind.MsSql, DbConnectionMode.Direct, _opt.TargetConnStr, parentTargetTable);
            // 사람이 알아볼 이름 컬럼을 고른다(NAME 우선, 없으면 첫 문자열 컬럼).
            var nameCol = cols.FirstOrDefault(c => c.Name.EndsWith("NAME", StringComparison.OrdinalIgnoreCase))
                       ?? cols.FirstOrDefault(c => c.DataType.Contains("char", StringComparison.OrdinalIgnoreCase));

            string select = nameCol != null
                ? $"SELECT RECORD_ID, CAST([{nameCol.Name}] AS nvarchar(200)) AS LBL FROM [{parentTargetTable}] ORDER BY LBL"
                : $"SELECT RECORD_ID, CAST(RECORD_ID AS nvarchar(20)) AS LBL FROM [{parentTargetTable}] ORDER BY RECORD_ID";

            await using var cn = new Microsoft.Data.SqlClient.SqlConnection(_opt.TargetConnStr);
            await cn.OpenAsync();
            await using var cmd = cn.CreateCommand();
            cmd.CommandText = select;
            cmd.CommandTimeout = 60;
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                long id = Convert.ToInt64(r.GetValue(0));
                string lbl = r.IsDBNull(1) ? "" : (r.GetValue(1)?.ToString() ?? "");
                list.Add(new ParentChoice { RecordId = id, Label = $"{lbl}  (#{id})" });
            }
        }
        catch { /* 후보를 못 읽어도 '버림' 만으로 창은 동작해야 한다 */ }
        return list;
    }

    /// <summary>각 고아 행의 소스 내용을 몇 컬럼만 요약해 보여 준다(무엇을 버리는지 알고 정하도록).</summary>
    public async Task FillPreviewsAsync(IEnumerable<OrphanRow> rows)
    {
        foreach (var g in rows.GroupBy(r => r.SourceTable))
        {
            try
            {
                await FillTablePreviewsAsync(g.Key, g.ToList());
            }
            catch { /* 미리보기는 보조 정보 — 실패해도 결정은 할 수 있어야 한다 */ }
        }
    }

    private async Task FillTablePreviewsAsync(string sourceTable, List<OrphanRow> rows)
    {
        var plan = MigrationPlan.Defaults()
            .FirstOrDefault(p => p.SourceTable.Equals(sourceTable, StringComparison.OrdinalIgnoreCase));
        if (plan == null) return;

        var cols = await TableInspector.GetColumnsAsync(
            _opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr, sourceTable);
        // PK + 앞쪽 비-FK 컬럼 몇 개만 — 전체를 보여주면 오히려 안 읽는다.
        var pick = new List<ColumnInfo>();
        var pk = cols.FirstOrDefault(c => c.Name.Equals(plan.SourcePk, StringComparison.OrdinalIgnoreCase));
        if (pk != null) pick.Add(pk);
        pick.AddRange(cols.Where(c => c != pk && !c.Name.EndsWith("_ID", StringComparison.OrdinalIgnoreCase)).Take(4));

        var dt = await TableInspector.GetRowsByIdsAsync(
            _opt.SourceKind, _opt.SourceMode, _opt.SourceConnStr, sourceTable,
            pick, plan.SourcePk, rows.Select(r => r.SourcePk).Distinct().ToList());

        var byId = new Dictionary<long, DataRow>();
        foreach (DataRow dr in dt.Rows)
            if (dt.Columns.Contains(plan.SourcePk) && long.TryParse(Convert.ToString(dr[plan.SourcePk]), out var id))
                byId[id] = dr;

        foreach (var r in rows)
            if (byId.TryGetValue(r.SourcePk, out var dr))
                r.Preview = string.Join(" · ", dt.Columns.Cast<DataColumn>()
                    .Where(c => !c.ColumnName.Equals(plan.SourcePk, StringComparison.OrdinalIgnoreCase))
                    .Select(c => $"{c.ColumnName}={Trim(dr[c])}"));
    }

    private static string Trim(object? v)
    {
        var s = (Convert.ToString(v) ?? "").Trim();
        return s.Length > 28 ? s[..28] + "…" : s;
    }
}
