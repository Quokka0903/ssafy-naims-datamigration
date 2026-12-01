namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>.grm 분석 결과 한 줄(화면은 <see cref="Kind"/> 에 따라 그린다).</summary>
/// <remarks>기본 글자색 #D1D1D1 = NAIMS2 디자인 표준 다크 본문 글자(DialogMessageForeground).</remarks>
public sealed record InspectionLine(InspectionLineKind Kind, string Text, string Key = "", string Color = InspectionLine.DefaultColor)
{
    /// <summary>본문 글자색(다크 테마 DialogMessageForeground).</summary>
    public const string DefaultColor = "#D1D1D1";

    public static InspectionLine Section(string text) => new(InspectionLineKind.Section, text);
    public static InspectionLine Message(string text, string color = DefaultColor) => new(InspectionLineKind.Message, text, Color: color);
    public static InspectionLine Kv(string key, string value) => new(InspectionLineKind.KeyValue, value, key + ":");
    public static InspectionLine Mono(string text) => new(InspectionLineKind.Mono, text);
}
