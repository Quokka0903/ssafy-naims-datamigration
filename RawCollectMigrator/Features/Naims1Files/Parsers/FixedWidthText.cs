using System.Globalization;
using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// NAIMS1 식별결과 파일(.cla · .fea)의 고정폭 텍스트 칸을 읽는 도구.
/// C++ 가 fprintf("%80s%30s…\n") 로 쓴 줄을 바이트 단위로 잘라 읽는다(CP949).
/// 숫자는 파일 형식이므로 문화권과 무관하게(InvariantCulture) 해석하고, 못 읽으면 0 이다.
/// </summary>
internal static class FixedWidthText
{
    /// <summary>CP949 같은 레거시 코드페이지를 쓰려면 공급자를 먼저 등록해야 한다(여러 번 등록해도 된다).</summary>
    static FixedWidthText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>레거시 파일 인코딩(CP949).</summary>
    public static Encoding Cp949 => Encoding.GetEncoding(949);

    /// <summary>
    /// 최대 count 바이트를 읽는다. 파일이 먼저 끝나면 남은 칸은 0 으로 둔다(레거시 판독기와 같다 — 끊긴 파일도 읽은 데까지 돌려준다).
    /// </summary>
    public static byte[] ReadBlock(Stream fs, int count)
    {
        var buf = new byte[count];
        int offset = 0;
        while (offset < count)
        {
            int n = fs.Read(buf, offset, count - offset);
            if (n <= 0) break;
            offset += n;
        }
        return buf;
    }

    /// <summary>정확히 count 바이트를 읽는다. 모자라면 EndOfStreamException.</summary>
    public static byte[] ReadExact(Stream fs, int count)
    {
        var buf = new byte[count];
        fs.ReadExactly(buf);
        return buf;
    }

    /// <summary>줄 끝(\r\n 또는 \n)이 있으면 건너뛴다. 없으면 위치를 되돌린다.</summary>
    public static void SkipNewline(Stream fs)
    {
        int b1 = fs.ReadByte();
        if (b1 == -1) return;
        if (b1 != '\r') fs.Position--;
        int b2 = fs.ReadByte();
        if (b2 == -1) return;
        if (b2 != '\n') fs.Position--;
    }

    /// <summary>칸 하나를 문자열로(앞뒤 공백 제거).</summary>
    public static string Text(byte[] buf, int offset, int count) => Cp949.GetString(buf, offset, count).Trim();

    /// <summary>칸 하나를 문자열로(NUL 도 지우고 앞뒤 공백 제거).</summary>
    public static string TextNoNul(Encoding enc, byte[] buf, int offset, int count) =>
        enc.GetString(buf, offset, count).Replace("\0", "", StringComparison.Ordinal).Trim();

    public static int Int(string s) =>
        int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public static long Long(string s) =>
        long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public static byte Byte(string s) =>
        byte.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (byte)0;

    public static double Double(string s) =>
        double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

    public static float Float(string s) =>
        float.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) ? v : 0f;
}
