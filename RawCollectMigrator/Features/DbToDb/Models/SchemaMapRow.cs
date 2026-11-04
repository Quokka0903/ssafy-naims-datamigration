namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>사전 매핑 리스트의 한 행(컬럼 1개).</summary>
public sealed class SchemaMapRow
{
    public string SourceTable { get; init; } = "";
    public string SourceColumn { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string TargetTable { get; init; } = "";
    public string TargetColumn { get; init; } = "";
    public string TargetType { get; init; } = "";
    /// <summary>일치 / 이름변경 / 소스에만 / 타겟에만.</summary>
    public string Status { get; init; } = "";
    /// <summary>mapping_rules.json 의 산출·변환 규칙(없으면 빈 문자열).</summary>
    public string Rule { get; init; } = "";
    /// <summary>규칙 판정(확정/미결/제외 등).</summary>
    public string Verdict { get; init; } = "";
    public string Note { get; init; } = "";
    /// <summary>FK·암호화·숨김·고정기본값·dedup키 등 부가 표식(쉼표 구분).</summary>
    public string Flags { get; init; } = "";
}
