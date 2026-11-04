using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

public sealed class RuleClassesFill
{
    public string Value { get; set; } = "-1";
    public List<string> Except { get; set; } = new();
    public string Note { get; set; } = "";
}
