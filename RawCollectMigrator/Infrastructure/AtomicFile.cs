using System.IO;

namespace RawCollectMigrator.Infrastructure;

/// <summary>
/// 파일을 「임시 파일에 쓴 뒤 교체」로 저장한다. <c>File.WriteAllText</c> 는 제자리 덮어쓰기라 쓰는 도중 프로세스가
/// 죽으면 반쪽 파일이 남는데, 그 파일을 읽는 쪽이 「깨졌으면 빈 값」으로 처리하면 다음 저장이 남은 내용을 지운다
/// (저장된 접속 목록 · 앱 설정이 그렇다). 이 방식은 쓰는 도중 죽어도 기존 파일이 온전히 남는다.
/// </summary>
internal static class AtomicFile
{
    /// <summary>
    /// 읽을 수 없게 깨진 파일을 지우지 않고 옆(<c>.broken_날짜</c>)으로 옮긴다. 깨진 파일을 「빈 값」으로 읽은 채 두면
    /// 다음 저장이 그 자리를 덮어써 남은 내용을 영구히 잃는다. 옮기지 못해도(잠김 등) 호출부를 막지 않고 null 을 돌려준다.
    /// </summary>
    internal static string? Quarantine(string path)
    {
        var broken = $"{path}.broken_{DateTime.Now:yyyyMMdd_HHmmss}";
        try { File.Move(path, broken, overwrite: true); return broken; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>UTF-8(BOM 없음)로 저장한다. 같은 폴더의 임시 파일을 거쳐 덮어쓰며, 실패해도 임시 파일을 남기지 않는다.</summary>
    internal static void WriteAllText(string path, string text)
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
