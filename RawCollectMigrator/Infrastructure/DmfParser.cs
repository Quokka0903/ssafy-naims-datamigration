using System.IO;
using System.Text;

namespace RawCollectMigrator.Infrastructure;

/// <summary>DMF(CP949 INI) 읽기 도우미.</summary>
public static class DmfParser
{
    /// <summary>정적 생성자. CP949 를 쓰기 위해 .NET 8 기본 미포함 인코딩 공급자를 등록한다.</summary>
    static DmfParser() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }

    /// <summary>자료관리파일의 고정 이름.</summary>
    public const string DmfFileName = "자료관리파일.DMF";

    /// <summary>
    /// 이관 항목 폴더에 대응하는 자료관리파일.DMF 경로를 찾는다.
    /// ② 계층(항목 폴더 안)을 먼저 보고, 없으면 ① 계층(바로 위 연동ID 폴더)으로 한 단계만 올라간다.
    /// 하위 전체 탐색은 하지 않는다 — 다른 발췌자료의 DMF 를 잘못 집어올 수 있기 때문이다.
    /// </summary>
    /// <param name="itemDir">발췌자료 폴더(.sd/.nb 또는 협대역 항목 폴더).</param>
    /// <returns>찾은 DMF 경로, 없으면 null.</returns>
    public static string? FindForItem(string itemDir)
    {
        try
        {
            var own = Path.Combine(itemDir, DmfFileName);
            if (File.Exists(own)) return own;

            var parent = Directory.GetParent(itemDir.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
            if (parent == null) return null;

            var up = Path.Combine(parent, DmfFileName);
            return File.Exists(up) ? up : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// DMF 파일을 읽어 섹션/키 사전으로 만든다. 인코딩은 UTF-8 BOM 이면 UTF-8, 아니면 CP949.
    /// 형식이 INI 라 관대하게 읽는다: 빈 줄·';'/'#' 주석은 건너뛰고, '=' 없는 줄은 무시하며,
    /// 섹션 밖의 키는 "" 섹션에 담는다. 중복 키는 마지막 값이 이긴다(WritePrivateProfileString 동작).
    /// 파일이 없거나 읽기에 실패하면 예외 대신 null — DMF 는 선택 입력이다.
    /// </summary>
    /// <param name="dmfPath">읽을 DMF 파일 경로.</param>
    /// <returns>파싱 결과. 파일 부재·읽기 실패·섹션 0개면 null.</returns>
    public static DmfInfo? TryParse(string? dmfPath)
    {
        if (string.IsNullOrEmpty(dmfPath) || !File.Exists(dmfPath)) return null;

        try
        {
            var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var current = "";

            foreach (var raw in File.ReadAllLines(dmfPath, DetectEncoding(dmfPath)))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;

                if (line[0] == '[' && line[^1] == ']')
                {
                    current = line[1..^1].Trim();
                    if (!sections.ContainsKey(current))
                        sections[current] = new Dictionary<string, string>(StringComparer.Ordinal);
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;

                if (!sections.TryGetValue(current, out var kv))
                    sections[current] = kv = new Dictionary<string, string>(StringComparer.Ordinal);

                kv[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }

            if (sections.Count == 0) return null;
            return new DmfInfo { SourcePath = dmfPath, Sections = sections };
        }
        catch { return null; }
    }

    /// <summary>UTF-8 BOM 이 있으면 UTF-8, 아니면 CP949(국내 레거시 관례).</summary>
    /// <param name="path">검사할 파일 경로.</param>
    /// <returns>사용할 인코딩.</returns>
    private static Encoding DetectEncoding(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> bom = stackalloc byte[3];
            if (fs.Length >= 3 && fs.Read(bom) == 3 &&
                bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
                return Encoding.UTF8;
        }
        catch { }
        try { return Encoding.GetEncoding(949); }
        catch { return Encoding.UTF8; }
    }
}
