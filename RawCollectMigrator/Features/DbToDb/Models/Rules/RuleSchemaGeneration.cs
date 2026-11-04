using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

public sealed class RuleSchemaGeneration
{
    public List<RuleGenerationProbe> Probes { get; set; } = new();
    /// <summary>프로브가 섞였을 때 행동. "fail" 이면 중단한다.</summary>
    public string OnMixed { get; set; } = "fail";
}
