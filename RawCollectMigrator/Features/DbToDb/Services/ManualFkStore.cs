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

    // [NAIMS-ISSUE:DECISION-OVERWRITE]
    /// <summary>
    /// 저장된 결정에 이번에 정한 결정을 겹친다(같은 키는 이번 것이 이긴다).
    /// 고아 해결 창은 <b>이번 리허설에서 미해결로 남은 행</b>만 보여 준다. 예전에는 그 행들만 파일에 써서,
    /// 이미 연결돼 이번 목록에 없는 행의 결정이 저장할 때마다 지워졌다 — 되돌림·전량 재구축 뒤에 같은 행이 다시
    /// 미해결이 되면 「버림」(기본값)으로 돌아가 있었다. 결정은 사람이 한 판단이므로 창에 안 보인다고 지우지 않는다.
    /// </summary>
    public static Dictionary<string, long> Overlay(IReadOnlyDictionary<string, long> saved, IReadOnlyDictionary<string, long> current)
    {
        var merged = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, parent) in saved) merged[key] = parent;
        foreach (var (key, parent) in current) merged[key] = parent;
        return merged;
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, long> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SavePath)!);
        File.WriteAllText(SavePath,
            JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
