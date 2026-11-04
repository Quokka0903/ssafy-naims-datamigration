namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>.grm 분석 결과 한 줄(화면은 <see cref="Kind"/> 에 따라 그린다).</summary>
public sealed record InspectionLine(InspectionLineKind Kind, string Text, string Key = "", string Color = "#e0e0e0")
{
    public static InspectionLine Section(string text) => new(InspectionLineKind.Section, text);
    public static InspectionLine Message(string text, string color = "#e0e0e0") => new(InspectionLineKind.Message, text, Color: color);
    public static InspectionLine Kv(string key, string value) => new(InspectionLineKind.KeyValue, value, key + ":");
    public static InspectionLine Mono(string text) => new(InspectionLineKind.Mono, text);
}
