using System.IO;
using System.Text;

namespace RawCollectMigrator.Infrastructure;

public static class AlgParser
{
    // EUC-KR 인코딩 1회 등록 (System.Text.Encoding.CodePages 패키지 없어도 .NET 8 Windows에서는 CP949 사용 가능)
    private static readonly Encoding EucKr = GetEucKr();

    private static Encoding GetEucKr()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            // [NAIMS-ISSUE:ALG-CP949] 보조정보.alg 한글 EUC-KR 인코딩
            return Encoding.GetEncoding(949);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    public static AlgInfo? TryParse(string algPath)
    {
        try
        {
            if (!File.Exists(algPath)) return null;
            var bytes = File.ReadAllBytes(algPath);
            if (bytes.Length < 266) return null;

            string Take(int offset, int length)
            {
                int len = Math.Min(length, bytes.Length - offset);
                if (len <= 0) return "";
                return EucKr.GetString(bytes, offset, len).TrimEnd('\0', ' ', '\r', '\n').Trim();
            }

            return new AlgInfo
            {
                DetPlatform     = Take(0, 30),
                DetVesselClass  = Take(30, 20),
                DetVesselName   = Take(50, 20),
                MissionDateFrom = Take(70, 8),
                MissionDateTo   = Take(78, 8),
                MissionSeaArea  = Take(86, 20),
                MissionSummary  = Take(106, 80),
                MissionComment  = Take(186, 80),
            };
        }
        catch
        {
            return null;
        }
    }
}
