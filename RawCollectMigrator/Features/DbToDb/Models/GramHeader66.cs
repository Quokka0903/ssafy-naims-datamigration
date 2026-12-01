using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// R8 66B 공통 gram 헤더 파서 (신규 NAIMS2 gram 포맷).
/// 원본 SSOT: AIATUSW/Model/GramHeader66.cs (NAIMS-II 260128_svn).
/// 서브 프로그램은 레거시(.grm) → 신규(R8) 판별 + 헤더 요약 미리보기 용도로만 최소 이식.
///
/// 바이트 레이아웃 (리틀엔디언, 66B):
///   GramType[2] + StartTS(16) + EndTS(16) + FrameCount(int32 4)
///   + IntegralTime(float 4) + BinResolution(double 8) + StartFreq(double 8) + EndFreq(double 8)
///
/// TIMESTAMP(16B) = ODBC SQL_TIMESTAMP_STRUCT — 연·월·일·시·분·초(각 uint16) + fraction(uint32 나노초).
///   [찾기:그램시각] 레이아웃 정본과 종전(SYSTEMTIME) 과의 차이는 <see cref="GramTimestamp"/> 에 적었다.
///
/// Frame 본문: (TS16 + float[BIN]) × FrameCount  (수동 계열)
/// 능동 계열(E0~E3)은 별도 고정 헤더 — 여기서는 미지원.
/// </summary>
public sealed class GramHeader66
{
    public const int TagSize = 2;
    public const int TimestampSize = 16;
    public const int BodySize = 64;
    public const int TotalSize = 66;

    public string GramType { get; init; } = "";
    public DateTime StartTime { get; init; }
    public DateTime EndTime { get; init; }
    public int FrameCount { get; init; }
    public float IntegralTime { get; init; }
    public double BinResolution { get; init; }
    public double StartFreq { get; init; }
    public double EndFreq { get; init; }

    public bool HasValidTimeRange => StartTime > DateTime.MinValue
                                   && EndTime > DateTime.MinValue
                                   && EndTime >= StartTime;

    public double IntervalSec
    {
        get
        {
            if (FrameCount > 1 && HasValidTimeRange)
                return (EndTime - StartTime).TotalSeconds / (FrameCount - 1);
            return IntegralTime > 0f ? IntegralTime : 0.0;
        }
    }

    public static GramHeader66? TryRead(byte[] bytes)
    {
        if (bytes == null || bytes.Length < TotalSize) return null;
        try
        {
            using var ms = new MemoryStream(bytes, 0, TotalSize, writable: false);
            using var br = new BinaryReader(ms, Encoding.ASCII, leaveOpen: false);

            var tagBytes = br.ReadBytes(TagSize);
            string tag = Encoding.ASCII.GetString(tagBytes);

            var start = ReadTimestamp(br);
            var end   = ReadTimestamp(br);
            int  frameCount    = br.ReadInt32();
            float integralTime = br.ReadSingle();
            double binRes      = br.ReadDouble();
            double startFreq   = br.ReadDouble();
            double endFreq     = br.ReadDouble();

            return new GramHeader66
            {
                GramType = tag,
                StartTime = start,
                EndTime = end,
                FrameCount = frameCount,
                IntegralTime = integralTime,
                BinResolution = binRes,
                StartFreq = startFreq,
                EndFreq = endFreq,
            };
        }
        catch { return null; }
    }

    /// <summary>
    /// 16바이트 시각값을 읽는다. [찾기:그램시각] 레이아웃은 <see cref="GramTimestamp"/> 하나뿐이다 —
    /// NAIMS2 가 261008 에 자동 판별·폴백을 없앴으므로 여기도 정본만 읽는다(옛 레이아웃을
    /// 섞어 보면 조용히 틀린 시각을 내준다).
    /// </summary>
    public static DateTime ReadTimestamp(BinaryReader br) => GramTimestamp.Read(br);

    /// <summary>알려진 R8 gram 태그 세트. 매치되지 않으면 레거시/미상.</summary>
    public bool IsKnownR8Tag => GramType switch
    {
        "L0" or "D0" or "V1" or "V2" or "V3" or "V4" or
        "DI" or "B0" or "S0" or "A0" or
        "E0" or "E1" or "E2" or "E3" => true,
        _ => false
    };
}
