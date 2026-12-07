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
        return DecisionFile.Read<DbToDbOptions.MissingFileDecision>(SavePath, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>저장 직전에 겹쳐 쓸 기존 결정을 읽는다. 읽지 못하면(잠김 등) 빈 값으로 오인하지 않고 예외 — 저장이 중단된다.</summary>
    public static Dictionary<string, DbToDbOptions.MissingFileDecision> LoadForUpdate() =>
        DecisionFile.Read<DbToDbOptions.MissingFileDecision>(SavePath, StringComparer.OrdinalIgnoreCase, strict: true);

    // [NAIMS-ISSUE:DECISION-OVERWRITE]
    /// <summary>
    /// 저장된 결정에 이번 창의 결정을 겹친다. 창에는 <b>이번 리허설에서 파일을 못 찾은 파일</b>만 보인다 —
    /// 예전에는 그 행들만 파일에 써서, 이번에 안 보인 파일(예: 파일을 구해 해소됨 · 되돌림 뒤 아직 안 나옴)의 결정이
    /// 저장할 때마다 지워졌다. 창에 보인 파일(<paramref name="shownKeys"/>)은 이번 창이 정한 대로(「빈 값」으로 되돌렸으면 제거),
    /// 안 보인 파일은 저장된 결정을 그대로 둔다. 고아·충돌 해결 창과 같은 규칙이다.
    /// </summary>
    public static Dictionary<string, DbToDbOptions.MissingFileDecision> Overlay(
        IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision> saved,
        IEnumerable<string> shownKeys,
        IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision> current)
    {
        var shown = new HashSet<string>(shownKeys, StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, DbToDbOptions.MissingFileDecision>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, decision) in saved)
            if (!shown.Contains(key)) merged[key] = decision;
        foreach (var (key, decision) in current) merged[key] = decision;
        return merged;
    }

    /// <summary>결정을 저장한다(실패는 예외).</summary>
    public static void Save(IReadOnlyDictionary<string, DbToDbOptions.MissingFileDecision> map)
    {
        DecisionFile.WriteAtomic(SavePath, JsonSerializer.Serialize(map, JsonFileOptions.Indented));
    }
}
