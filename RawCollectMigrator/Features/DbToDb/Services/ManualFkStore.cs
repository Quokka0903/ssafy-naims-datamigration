using System.IO;
using System.Text.Json;
using RawCollectMigrator.Infrastructure;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 고아 레코드 결정(결정 키 → 붙일 부모의 소스 PK, 0 = 버림)의 저장소. config/manual_fk.json.
/// 결정이 재실행에도 이어지게 한다.
/// </summary>
public static class ManualFkStore
{
    private static string SavePath =>
        Path.Combine(AppContext.BaseDirectory, "config", "manual_fk.json");

    /// <summary>저장된 결정을 읽는다. 읽기 실패는 '지정 없음' 과 같게 다룬다.</summary>
    public static Dictionary<string, long> Load()
    {
        try
        {
            if (File.Exists(SavePath))
                return JsonSerializer.Deserialize<Dictionary<string, long>>(File.ReadAllText(SavePath))
                       ?? new Dictionary<string, long>();
        }
        catch { }
        return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, long> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath)!);
        File.WriteAllText(SavePath,
            JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
