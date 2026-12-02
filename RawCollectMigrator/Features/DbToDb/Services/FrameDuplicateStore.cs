using System.IO;
using System.Text.Json;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

public static class FrameDuplicateStore
{
    public static string SavePath => Path.Combine(AppContext.BaseDirectory, "config", "frame_duplicate_decisions.json");
    public static Dictionary<string, FrameDuplicateDecision> Load(string? path = null)
    {
        try
        {
            if (File.Exists(path ?? SavePath))
                return JsonSerializer.Deserialize<Dictionary<string, FrameDuplicateDecision>>(File.ReadAllText(path ?? SavePath)) ?? new();
        }
        catch { } // 선택 파일이 없거나 읽히지 않으면 미결이다. 자동 수용하지 않는다.
        return new();
    }
    public static void Save(IReadOnlyDictionary<string, FrameDuplicateDecision> decisions, string? path = null)
    {
        var destination = path ?? SavePath;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(decisions, JsonFileOptions.Indented));
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
