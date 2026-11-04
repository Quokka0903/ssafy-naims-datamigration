using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;
using static RawCollectMigrator.Features.Naims1Files.Parsers.FixedWidthText;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 협대역 정밀분석 결과 파일 판독: nb_식별결과.fea(특징) · nb_식별결과.cla(식별) · 식별파라미터.dat(채점 파라미터).
/// 형식 근거: NAIMS1 APU 소스 FileReadWriteFunc.cpp(쓰는 쪽 fprintf) — D:\NAIMS1_Ref 참고자료 번들.
/// 고정폭 칸은 NUL 과 앞뒤 공백을 지운다. 파일이 없으면 FileNotFoundException, 줄이 모자라면 EndOfStreamException.
/// </summary>
public static class NbResultReader
{
    /// <summary>.fea 헤더: "%80s%30s%30s%10s%20s%8s%8s" — 탐지 소나 칸이 10 이다(.cla 는 30).</summary>
    private const int FeaHeaderLength = 80 + 30 + 30 + 10 + 20 + 8 + 8;

    /// <summary>.cla 헤더: "%80s%30s%30s%30s%20s%8s%8s".</summary>
    private const int ClaHeaderLength = 80 + 30 + 30 + 30 + 20 + 8 + 8;

    /// <summary>
    /// .fea 특징 한 줄 길이(줄 끝 제외). C++ FileReadWriteFunc.cpp 의 fprintf 4번:
    /// "%8d%16d%16d%16.7f×5"(120) + "%6s%10d%2d%240s%20s%20s%2s%16.7f"(316) + "%3s%8d%240s%80s%80s"(411) + "%16.7f%16.7f%2d%8d%2d"(44) = 891.
    /// ※ N1toN2 판은 893(DB적용ID 10칸)으로 읽어 줄 끝 2바이트를 칸으로 먹었고, 그 탓에 GramAppliedState 가 늘 0 이었다.
    /// </summary>
    private const int FeatureLength = 891;

    /// <summary>.cla 가설 한 줄 길이(줄 끝 제외).</summary>
    private const int HypothesisLength = 352;

    /// <summary>특징 파일(nb_식별결과.fea)을 읽는다.</summary>
    public static NbFeatureInfo ReadFeatures(string filePath, Encoding? enc = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException(filePath);
        enc ??= Cp949;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        var info = new NbFeatureInfo();
        var h = ReadLine(fs, FeaHeaderLength);
        info.Header.RawAcousticDataFileName = T(enc, h, 0, 80);
        info.Header.DetectSystem = T(enc, h, 80, 30);
        info.Header.DetectShipName = T(enc, h, 110, 30);
        info.Header.DetectSonar = T(enc, h, 140, 10);
        info.Header.DetectDate = T(enc, h, 150, 20);
        info.Header.AnalyzerId = T(enc, h, 170, 8);
        info.Header.ClassificationEquipment = T(enc, h, 178, 8);

        info.Count = Int(enc.GetString(ReadLine(fs, 8)));
        for (int i = 0; i < info.Count; i++)
            info.Features.Add(ParseFeature(enc, ReadLine(fs, FeatureLength)));
        return info;
    }

    /// <summary>식별결과 파일(nb_식별결과.cla)을 읽는다.</summary>
    public static NbClassificationResult ReadClassification(string filePath, Encoding? enc = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException(filePath);
        enc ??= Cp949;
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = new NbClassificationResult();
        var h = ReadLine(fs, ClaHeaderLength);
        result.Header.RawAcousticDataFileName = T(enc, h, 0, 80);
        result.Header.DetectSystem = T(enc, h, 80, 30);
        result.Header.DetectShipName = T(enc, h, 110, 30);
        result.Header.DetectSonar = T(enc, h, 140, 30);
        result.Header.DetectDate = T(enc, h, 170, 20);
        result.Header.AnalyzerId = T(enc, h, 190, 8);
        result.Header.ClassificationEquipment = T(enc, h, 198, 8);

        result.Count = Int(enc.GetString(ReadLine(fs, 8)));
        for (int i = 0; i < result.Count; i++)
            result.Hypotheses.Add(ParseHypothesis(enc, ReadLine(fs, HypothesisLength)));
        return result;
    }

    /// <summary>채점 파라미터(식별파라미터.dat, 이진: int 개수 + 레코드)를 읽는다.</summary>
    public static List<NbScoringParam> ReadScoringParams(string filePath, Encoding? enc = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException(filePath);
        enc ??= Cp949;
        var list = new List<NbScoringParam>();
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var br = new BinaryReader(fs);

        int count = br.ReadInt32();
        for (int i = 0; i < count; i++)
        {
            list.Add(new NbScoringParam
            {
                Hyp = br.ReadInt32(),
                ShipSub = Fixed(enc, br.ReadBytes(13)),
                ClassName = Fixed(enc, br.ReadBytes(31)),
                VesselName = Fixed(enc, br.ReadBytes(31)),
                DetPlatform = Fixed(enc, br.ReadBytes(31)),
                SpeedLow = Fixed(enc, br.ReadBytes(31)),
                SpeedHigh = Fixed(enc, br.ReadBytes(31)),
            });
        }
        return list;
    }

    private static byte[] ReadLine(FileStream fs, int length)
    {
        var buf = ReadExact(fs, length);
        SkipNewline(fs);
        return buf;
    }

    private static string T(Encoding enc, byte[] b, int offset, int count) => TextNoNul(enc, b, offset, count);

    private static string Fixed(Encoding enc, byte[] b) => TextNoNul(enc, b, 0, b.Length);

    private static NbFeature ParseFeature(Encoding enc, byte[] r) => new()
    {
        // 0..119
        FeatureNumber = Int(T(enc, r, 0, 8)),
        StartTime = Int(T(enc, r, 8, 16)),
        EndTime = Int(T(enc, r, 24, 16)),
        StartFreq = Double(T(enc, r, 40, 16)),
        EndFreq = Double(T(enc, r, 56, 16)),
        CenterFreq = Double(T(enc, r, 72, 16)),
        FundamentalFreq = Double(T(enc, r, 88, 16)),
        Resolution = Double(T(enc, r, 104, 16)),
        // 120..435
        Stable = T(enc, r, 120, 6),
        LineWidth = Int(T(enc, r, 126, 10)),
        LineType = Byte(T(enc, r, 136, 2)),
        HarmonicList = T(enc, r, 138, 240),
        NoiseSource = T(enc, r, 378, 20),
        NoiseSource2 = T(enc, r, 398, 20),
        Gram = T(enc, r, 418, 2),
        SourceLevel = Double(T(enc, r, 420, 16)),
        // 436..846
        Cpa = T(enc, r, 436, 3),
        Hypersis = Int(T(enc, r, 439, 8)),
        Comment = T(enc, r, 447, 240),
        GramFileName = T(enc, r, 687, 80),
        AudioFileName = T(enc, r, 767, 80),
        // 847..890: "%16.7f%16.7f%2d%8d%2d"
        Speed = Double(T(enc, r, 847, 16)),
        Score = Double(T(enc, r, 863, 16)),
        AppliedState = Byte(T(enc, r, 879, 2)),
        DbApplyId = Int(T(enc, r, 881, 8)),
        GramAppliedState = Byte(T(enc, r, 889, 2)),
    };

    private static NbHypResult ParseHypothesis(Encoding enc, byte[] r) => new()
    {
        HypNumber = Int(T(enc, r, 0, 8)),
        ClassName = T(enc, r, 8, 30),
        ClassEName = T(enc, r, 38, 30),
        VesselName = T(enc, r, 68, 30),
        VesselEName = T(enc, r, 98, 30),
        Score = Float(T(enc, r, 128, 16)),
        Speed = Float(T(enc, r, 144, 16)),
        MatchingRate = Float(T(enc, r, 160, 16)),
        Latitude = T(enc, r, 176, 20),
        Longitude = T(enc, r, 196, 20),
        Distance = Float(T(enc, r, 216, 16)),
        BladeNum = Int(T(enc, r, 232, 2)),
        Comment = T(enc, r, 234, 80),
        GramSnippetCount = Int(T(enc, r, 314, 8)),
        AudioSnippetCount = Int(T(enc, r, 322, 8)),
        AppliedState = Byte(T(enc, r, 330, 2)),
        DbAppliedDate = T(enc, r, 332, 20),
    };
}
