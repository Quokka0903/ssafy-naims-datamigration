using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

/// <summary>세대 판정용 프로브 한 건 (JSON schemaGeneration.probes[]).</summary>
public sealed class RuleGenerationProbe
{
    public string Id { get; set; } = "";
    public string Table { get; set; } = "";
    public string Column { get; set; } = "";
    /// <summary>어느 261103 종합묶음에서 들어온 열인지 — 섞인 DB 를 되짚을 때 쓴다.</summary>
    public string Bundle { get; set; } = "";
}
