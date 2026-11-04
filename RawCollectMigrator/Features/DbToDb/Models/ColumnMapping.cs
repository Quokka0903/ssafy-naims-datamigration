namespace RawCollectMigrator.Features.DbToDb.Models;

public sealed class ColumnMapping
{
    public string SourceName { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string TargetName { get; init; } = "";
    public string TargetType { get; init; } = "";
    public MappingStatus Status { get; init; }
    public string Rule { get; init; } = "";
    public string Note { get; init; } = "";

    public string SourceText => string.IsNullOrEmpty(SourceName) ? "-" : $"{SourceName}  ({SourceType})";
    public string TargetText => string.IsNullOrEmpty(TargetName) ? "-" : $"{TargetName}  ({TargetType})";

    public string StatusText => Status switch
    {
        MappingStatus.Exact      => "일치",
        MappingStatus.Renamed    => "이름변경",
        MappingStatus.SourceOnly => "소스에만",
        MappingStatus.TargetOnly => "타겟에만",
        _ => ""
    };

    /// <summary>DataGrid 행 색상 트리거용.</summary>
    public string StatusKey => Status.ToString();

    /// <summary>타입이 서로 호환되지 않아 변환이 필요한지.</summary>
    public bool TypeChanged =>
        !string.IsNullOrEmpty(SourceType) &&
        !string.IsNullOrEmpty(TargetType) &&
        !string.Equals(SourceType, TargetType, StringComparison.OrdinalIgnoreCase);
}
