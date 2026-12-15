using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.ExtractRaw.Services;

/// <summary>
/// Fasoo DRM 로 감싼 파일을 알아본다. 현장 자료에는 SPSlist.txt 같은 인덱스 파일이 이 컨테이너에
/// 암호화돼 있는 경우가 있다(실측: 단주기원음자료\FTASTCIS_…\SPSlist.txt 7,984B — 머리가
/// <c>&lt;!-- FasooSecureContainer - Ver FSN 1.1 --&gt;</c>). 알아보지 못하면 판독기는
/// 「이벤트 헤더 인식 실패」 같은 파서 결함처럼 보이는 오류를 내서 원인을 찾기 어렵다.
/// 복호화는 하지 않는다 — 원인을 정확히 알리고, 호출부의 대체 순서(SPSlist → 이벤트리스트.lst)는 그대로 둔다.
/// </summary>
internal static class DrmContainer
{
    private const string Signature = "FasooSecureContainer";

    /// <summary>사용자에게 보이는 오류 문구. 원본 파일을 풀어 다시 받아야 한다는 것까지 담는다.</summary>
    public const string Message =
        "Fasoo DRM 암호화 파일이라 읽을 수 없음 — 복호화된 사본이 필요합니다";

    /// <summary>앞부분 바이트가 Fasoo 컨테이너 표지로 시작하는지.</summary>
    public static bool IsFasoo(ReadOnlySpan<byte> head)
    {
        var n = Math.Min(head.Length, 64);
        return Encoding.ASCII.GetString(head[..n]).Contains(Signature, StringComparison.Ordinal);
    }

    /// <summary>파일 머리만 읽어 판정한다. 읽을 수 없으면 false(기존 오류 경로가 처리한다).</summary>
    public static bool IsFasoo(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> buf = stackalloc byte[64];
            var n = fs.Read(buf);
            return IsFasoo(buf[..n]);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
