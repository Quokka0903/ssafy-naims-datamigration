using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>
/// 0 값 행(결함 표식) 사후 점검 범위 (JSON zeroRowAudit).
/// <para>열 이름 목록은 NAIMS2 측 D_Check_ZeroRows.sql 을 옮겨 적은 것이다 — 경로로 참조하지 않는다.</para>
/// </summary>
public sealed class RuleZeroRowAudit
{
    /// <summary>enum 으로 보고 0 을 결함으로 세는 열 이름(정수형일 때만).</summary>
    public List<string> Columns { get; set; } = new();
    /// <summary>RawCollectMigrator 가 SQL 을 손으로 쓰는 표.</summary>
    public List<string> HandWrittenTables { get; set; } = new();
    public string Note { get; set; } = "";
}
