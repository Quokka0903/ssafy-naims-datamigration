using System.IO;
using System.Text.Json;
using RawCollectMigrator.Infrastructure;
using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// 파일 부재 결정(파일명 → 빈 값 / 버림 / 대체 파일)의 저장소. config/manual_files.json.
/// 결정이 재실행에도 이어지게 한다 — 매번 다시 고르게 하면 결국 아무도 안 고르게 된다.
/// </summary>
public static class ManualFileDecisionStore
{
    private static string SavePath =>
        Path.Combine(AppContext.BaseDirectory, "config", "manual_files.json");

    /// <summary>저장된 결정을 읽는다. 읽기 실패는 '지정 없음' 과 같게 다룬다.</summary>
    public static Dictionary<string, DbToDbOptions.MissingFileDecision> Load()
    {
        try
        {
            if (File.Exists(SavePath))
                return JsonSerializer
                    .Deserialize<Dictionary<string, DbToDbOptions.MissingFileDecision>>(
                        File.ReadAllText(SavePath))
                    ?? new Dictionary<string, DbToDbOptions.MissingFileDecision>(StringComparer.OrdinalIgnoreCase);
        }
        catch { /* 이관을 막을 이유가 아니다 */ }
        return new Dictionary<string, DbToDbOptions.MissingFileDecision>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath)!);
        File.WriteAllText(SavePath,
            JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
