using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Models.Rules;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:DB선택] [찾기:타겟판정]
/// <summary>
/// 한 MsSQL 서버 안의 DB 를 나열하고 각각을 타겟으로 쓸 수 있는지 판정한다(읽기 전용).
///
/// <para><b>왜 있나 (2026-12-01).</b> 연결 탐색 창은 서버(호스트·인스턴스)까지만 찾고, 고르면
/// 접속문자열에 <c>Database=master</c> 를 박았다. 그 접속으로 리허설을 돌리자 매핑이 22개 표 전부
/// "타겟 스키마 없음" 으로 무너졌다. 서버를 고른 뒤 <b>그 안의 DB 를 판정과 함께 보여 주고 고르게</b> 한다.</para>
///
/// <para>판정 규칙은 <see cref="TargetDatabaseInfo.Classify"/> 하나이고, 이관 직전 실측
/// (<see cref="TargetProfile.ProbeAsync"/>)도 같은 규칙과 같은 프로브(<c>mapping_rules.json</c>
/// <c>schemaGeneration.probes</c>)를 쓴다.</para>
/// </summary>
public static class TargetDatabaseCatalog
{
    /// <summary>
    /// 서버 접속문자열(Database 는 무시한다)로 붙어 접근 권한이 있는 온라인 DB 를 판정과 함께 돌려준다.
    /// 시스템 DB 도 목록에 넣는다 — 숨기면 "왜 master 가 안 보이지" 가 되므로 판정으로 막는다.
    /// </summary>
    public static async Task<List<TargetDatabaseInfo>> ListAsync(string serverConnStr, CancellationToken ct = default)
    {
        var b = new SqlConnectionStringBuilder(serverConnStr) { InitialCatalog = "" };
        var list = new List<TargetDatabaseInfo>();

        await using var cn = new SqlConnection(b.ConnectionString);
        await cn.OpenAsync(ct);

        var names = new List<string>();
        await using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT name FROM sys.databases " +
                "WHERE state_desc = N'ONLINE' AND HAS_DBACCESS(name) = 1 ORDER BY name";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) names.Add(r.GetString(0));
        }

        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (tables, columns, userTables) = await CountAsync(cn, name, ct);
                int probes = MigrationRules.Model.SchemaGeneration.Probes.Count;
                list.Add(new TargetDatabaseInfo(name,
                    TargetDatabaseInfo.Classify(name, tables, columns, probes),
                    tables, columns, probes, userTables));
            }
            catch (SqlException)
            {
                // 목록에 보이는데 카탈로그를 못 읽는 DB(권한·복원 중 등)는 고를 수 없게 NAIMS2 아님으로 둔다.
                list.Add(new TargetDatabaseInfo(name, TargetDatabaseKind.NotNaims2, 0, 0, 0, 0));
            }
        }
        return list;
    }

    /// <summary>
    /// <paramref name="database"/> 안에서 세대 프로브 표·열의 실재 수와 사용자 표 수를 센다.
    /// <paramref name="database"/> 가 비면 연결의 현재 DB 를 본다.
    /// </summary>
    public static async Task<(int ProbeTables, int ProbeColumns, int UserTables)> CountAsync(
        SqlConnection cn, string? database, CancellationToken ct = default)
    {
        var probes = MigrationRules.Model.SchemaGeneration.Probes;
        // DB 이름은 sys.databases 에서 온 값이지만, 3부 이름에 넣으므로 반드시 대괄호로 감싼다.
        string prefix = string.IsNullOrEmpty(database) ? "" : "[" + database.Replace("]", "]]") + "].";

        var tableIn = new List<string>();
        var colPairs = new List<string>();
        await using var cmd = cn.CreateCommand();
        for (int i = 0; i < probes.Count; i++)
        {
            cmd.Parameters.Add(new SqlParameter("@t" + i, probes[i].Table));
            cmd.Parameters.Add(new SqlParameter("@c" + i, probes[i].Column));
            tableIn.Add("@t" + i);
            colPairs.Add($"(t.name = @t{i} AND c.name = @c{i})");
        }
        string tablesWhere = tableIn.Count > 0 ? $"name IN ({string.Join(", ", tableIn)})" : "1 = 0";
        string colsWhere = colPairs.Count > 0 ? string.Join(" OR ", colPairs) : "1 = 0";

        cmd.CommandText =
            $"SELECT (SELECT COUNT(DISTINCT name) FROM {prefix}sys.tables WHERE {tablesWhere}), " +
            $"(SELECT COUNT(*) FROM {prefix}sys.columns c JOIN {prefix}sys.tables t ON t.object_id = c.object_id WHERE {colsWhere}), " +
            $"(SELECT COUNT(*) FROM {prefix}sys.tables WHERE is_ms_shipped = 0)";
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return (r.GetInt32(0), r.GetInt32(1), r.GetInt32(2));
    }
}
