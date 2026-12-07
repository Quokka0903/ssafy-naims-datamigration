using System.IO;
using System.Text.Json;

namespace RawCollectMigrator.Features.DbToDb.Services;

// [NAIMS-ISSUE:DECISION-FILE]
/// <summary>
/// 사람이 한 판단(고아 연결 · 파일 부재 · 멱등 충돌 · 프레임 중복)을 담은 config/*.json 의 읽기·쓰기.
/// 종전에는 ① 쓰다가 죽으면 파일이 반쪽이 됐고(File.WriteAllText 는 제자리 덮어쓰기) ② 읽기 실패를 조용히 삼킨 채
/// 빈 결정으로 이관하고, 다음 저장이 깨진 파일을 <b>덮어써</b> 복구할 단서까지 없앴다.
/// 이제 쓰기는 임시 파일 → 교체로 하고, 파싱이 깨진 파일은 지우지 않고 <c>.broken_&lt;시각&gt;</c> 으로 비켜 둔다.
/// 읽기 실패 자체는 여전히 '지정 없음'(이관을 막지 않는다) — 기본값이 안전한 쪽(유지·버림)이기 때문이다.
/// </summary>
internal static class DecisionFile
{
    /// <summary>
    /// 결정 사전을 읽는다. 없으면 빈 사전. 잠김 등 읽기 오류는 파일을 건드리지 않고 빈 사전.
    /// JSON 이 깨졌으면 파일을 <c>.broken_&lt;시각&gt;</c> 으로 옮기고(다음 저장이 덮어쓰지 않게) 빈 사전.
    /// </summary>
    // strict: 「읽은 것에 겹쳐 다시 쓰는」 저장 경로용이다 — 잠김 등으로 못 읽은 것을 빈 사전으로 오인해 겹쳐 쓰면
    //   안 보이던 결정이 지워지므로, strict 이면 읽기 오류(잠김·권한)를 예외로 올려 저장을 중단시킨다. (깨진 JSON 은 그대로 .broken_ 보존 후 빈 사전.)
    internal static Dictionary<string, T> Read<T>(string path, IEqualityComparer<string> comparer, bool strict = false)
    {
        var result = new Dictionary<string, T>(comparer);
        if (!File.Exists(path)) return result;

        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (!strict && ex is IOException or UnauthorizedAccessException) { return result; }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, T>>(text);
            if (parsed != null)
                foreach (var (key, value) in parsed) result[key] = value;
        }
        catch (JsonException) { Quarantine(path); }
        return result;
    }

    /// <summary>깨진 결정 파일을 지우지 않고 옆으로 옮긴다. 옮기지 못해도 이관을 막지 않는다.</summary>
    internal static string? Quarantine(string path)
    {
        var broken = $"{path}.broken_{DateTime.Now:yyyyMMdd_HHmmss}";
        try { File.Move(path, broken, overwrite: true); return broken; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>임시 파일에 쓴 뒤 교체한다 — 쓰는 도중 죽어도 기존 파일이 온전히 남는다.</summary>
    internal static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
