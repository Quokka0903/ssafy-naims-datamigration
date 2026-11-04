using System.IO;
using System.Text.Json;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>멱등 충돌 결정(결정 키 → 유지 / 덮어쓰기 / 새 값)의 저장소. config/manual_conflicts.json.</summary>
public static class ManualConflictStore
{
    private static string SavePath =>
        Path.Combine(AppContext.BaseDirectory, "config", "manual_conflicts.json");

    /// <summary>저장된 결정을 읽는다. 읽기 실패는 '지정 없음' 과 같게 다룬다 — 이관을 막을 이유가 아니다.</summary>
    public static Dictionary<string, DbToDbOptions.ConflictDecision> Load()
    {
        try
        {
            if (File.Exists(SavePath))
                return JsonSerializer
                    .Deserialize<Dictionary<string, DbToDbOptions.ConflictDecision>>(File.ReadAllText(SavePath))
                    ?? new Dictionary<string, DbToDbOptions.ConflictDecision>(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return new Dictionary<string, DbToDbOptions.ConflictDecision>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath)!);
        File.WriteAllText(SavePath,
            JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
