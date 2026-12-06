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
        return DecisionFile.Read<DbToDbOptions.ConflictDecision>(SavePath, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>저장 직전에 겹쳐 쓸 기존 결정을 읽는다. 읽지 못하면(잠김 등) 빈 값으로 오인하지 않고 예외 — 저장이 중단된다.</summary>
    public static Dictionary<string, DbToDbOptions.ConflictDecision> LoadForUpdate() =>
        DecisionFile.Read<DbToDbOptions.ConflictDecision>(SavePath, StringComparer.OrdinalIgnoreCase, strict: true);

    // [NAIMS-ISSUE:DECISION-OVERWRITE]
    /// <summary>
    /// 저장된 결정에 이번 창의 결정을 겹친다. 창에 <b>보인 행</b>(<paramref name="shownKeys"/>)은 이번 창이 정한 대로(유지로 되돌렸으면
    /// 파일에서 빠진다), 창에 안 보인 행의 저장된 결정은 그대로 둔다. 예전에는 보인 행만 파일에 써서, 덮어쓰기를 적용한 뒤
    /// 충돌이 사라져 목록에서 빠진 행의 결정이 저장할 때마다 지워졌다 — 기준본으로 되돌려 다시 이관하면 처음부터 다시 정해야 했다.
    /// </summary>
    public static Dictionary<string, DbToDbOptions.ConflictDecision> Overlay(
        IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision> saved,
        IEnumerable<string> shownKeys,
        IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision> current)
    {
        var shown = new HashSet<string>(shownKeys, StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, DbToDbOptions.ConflictDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, decision) in saved)
            if (!shown.Contains(key)) merged[key] = decision;
        foreach (var (key, decision) in current) merged[key] = decision;
        return merged;
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, DbToDbOptions.ConflictDecision> map)
    {
        DecisionFile.WriteAtomic(SavePath, JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
