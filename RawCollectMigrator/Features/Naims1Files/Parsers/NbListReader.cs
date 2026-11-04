using System.Globalization;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 수집원음 NBlist.txt 판독. 한 줄의 토큰은 NUL 로 나뉘고(없으면 공백 · 탭), C++ 처럼 8토큰 이상인 줄만 쓴다.
/// 추출 크기가 0 이하이거나 시작 프레임이 음수인 줄은 건너뛴다.
/// </summary>
public static class NbListReader
{
    /// <summary>C++ 가 가정한 최소 토큰 수(0 = 종류, 3 = 크기, 7 = 시작 프레임).</summary>
    private const int MinTokens = 8;

    private static readonly char[] WhitespaceSeparators = { '\t', ' ' };

    /// <summary>NBlist.txt 를 읽는다. 파일이 없으면 빈 목록. 인코딩을 주지 않으면 시스템 기본(한국어 Windows 면 CP949).</summary>
    public static List<NbListRow> Read(string path, Encoding? encoding = null)
    {
        encoding ??= Encoding.Default;
        var rows = new List<NbListRow>();
        if (!File.Exists(path)) return rows;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        while (ReadLineRaw(fs) is { } line)
        {
            if (line.Length == 0) continue;
            if (ParseRow(TrimNewline(line), encoding) is { } row) rows.Add(row);
        }
        return rows;
    }

    private static NbListRow? ParseRow(byte[] line, Encoding encoding)
    {
        var tokens = SplitByNull(line, encoding).Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
        if (tokens.Length <= 1)
        {
            // 진짜 공백/탭 구분 텍스트면 그것으로 다시 나눈다.
            var s = encoding.GetString(line).Trim();
            if (s.Length == 0) return null;
            tokens = s.Split(WhitespaceSeparators, StringSplitOptions.RemoveEmptyEntries);
        }
        if (tokens.Length < MinTokens) return null;

        string typeText = tokens[0];
        int extractSize = ParseInt(tokens[3]);
        int startFrame = ParseInt(tokens[7]);
        if (extractSize <= 0 || startFrame < 0) return null;

        int endFrame = startFrame + (extractSize / 4);   // C++ 와 같다
        return new NbListRow(typeText, TypeCodeOf(typeText), startFrame, endFrame, extractSize, tokens);
    }

    private static int TypeCodeOf(string typeText) => typeText switch
    {
        "협대역" => 1,
        "DIFAR" => 2,
        "협대역/DIFAR" => 2,
        "BT" => 3,
        "AN" => 4,
        "DICASS" => 8,
        _ => 0,
    };

    /// <summary>\n 까지 한 줄(\n 제외). 파일 끝이면 null.</summary>
    private static byte[]? ReadLineRaw(FileStream fs)
    {
        if (fs.Position >= fs.Length) return null;
        var buf = new List<byte>(256);
        while (fs.Position < fs.Length)
        {
            int b = fs.ReadByte();
            if (b < 0 || b == '\n') break;
            buf.Add((byte)b);
        }
        return buf.ToArray();
    }

    private static IEnumerable<string> SplitByNull(byte[] bytes, Encoding enc)
    {
        int start = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            yield return start < i ? enc.GetString(bytes, start, i - start) : "";
            start = i + 1;
        }
        if (start < bytes.Length)
            yield return enc.GetString(bytes, start, bytes.Length - start);
    }

    private static byte[] TrimNewline(byte[] src)
    {
        int end = src.Length;
        while (end > 0 && src[end - 1] is (byte)'\r' or (byte)'\n') end--;
        return end == src.Length ? src : src[..end];
    }

    private static int ParseInt(string s) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
