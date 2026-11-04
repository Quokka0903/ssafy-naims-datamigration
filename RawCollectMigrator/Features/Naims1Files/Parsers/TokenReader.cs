using System.Globalization;
using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>공백으로 나뉜 토큰을 하나씩 읽는다(.set 처럼 C++ fscanf("%d %s …") 로 읽던 파일용).</summary>
internal sealed class TokenReader
{
    private readonly TextReader _r;

    public TokenReader(TextReader r) => _r = r;

    /// <summary>다음 토큰. 더 없으면 EndOfStreamException.</summary>
    public string NextToken()
    {
        int ch = _r.Read();
        while (ch != -1 && char.IsWhiteSpace((char)ch)) ch = _r.Read();
        if (ch == -1) throw new EndOfStreamException("Unexpected EOF while reading .set");

        var sb = new StringBuilder();
        while (ch != -1 && !char.IsWhiteSpace((char)ch))
        {
            sb.Append((char)ch);
            ch = _r.Read();
        }
        return sb.ToString();
    }

    /// <summary>다음 토큰을 정수로(못 읽으면 0).</summary>
    public int NextInt() =>
        int.TryParse(NextToken(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    /// <summary>다음 토큰을 실수로(못 읽으면 0).</summary>
    public double NextDouble() =>
        double.TryParse(NextToken(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

    /// <summary>남은 토큰 전부.</summary>
    public List<string> Rest()
    {
        var rest = new List<string>();
        while (true)
        {
            try { rest.Add(NextToken()); }
            catch (EndOfStreamException) { return rest; }
        }
    }
}
