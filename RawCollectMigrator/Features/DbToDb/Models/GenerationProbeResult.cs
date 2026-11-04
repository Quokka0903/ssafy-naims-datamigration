namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>프로브 한 건의 측정 결과.</summary>
public sealed record GenerationProbeResult(string Id, string Table, string Column, string Bundle, bool Present)
{
    public override string ToString() => $"{Id}({Table}.{Column}) = {(Present ? "있음" : "없음")}";
}
