using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RawCollectMigrator.Features.DbToDb;

public sealed class RuleEncrypted
{
    public List<string> Mssql { get; set; } = new();
    public List<string> Oracle { get; set; } = new();
}
