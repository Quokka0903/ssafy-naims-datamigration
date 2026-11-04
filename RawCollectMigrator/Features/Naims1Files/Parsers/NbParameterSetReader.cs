using System.Globalization;
using System.IO;
using System.Text;
using RawCollectMigrator.Features.Naims1Files.Models;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>
/// 협대역 정밀신호처리파라미터(.set) 판독. 공백으로 나뉜 토큰 파일이다:
/// 전처리 · 창 · 잡음 정규화 · 적분 값 뒤에 대역(버니어 4개 + DEMON 5개 = 9토큰) N개, 맨 끝 2토큰이 A/B 눈금.
/// </summary>
public static class NbParameterSetReader
{
    /// <summary>C++ 와 같이 FFT 크기는 파일 값과 무관하게 4096 을 쓴다.</summary>
    private const int EffectiveFftSize = 4096;

    /// <summary>대역 하나의 토큰 수(버니어 4 + DEMON 5).</summary>
    private const int TokensPerBand = 9;

    /// <summary>.set 을 읽는다. 끝의 A/B 눈금이 없거나 대역 토큰 수가 9의 배수가 아니면 FormatException.</summary>
    public static NbParameterSet Read(string filePath, Encoding? enc = null)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException(filePath);
        enc ??= FixedWidthText.Cp949;
        using var sr = new StreamReader(filePath, enc, detectEncodingFromByteOrderMarks: true);
        var tr = new TokenReader(sr);

        var p = ReadHead(tr);
        var rest = tr.Rest();
        if (rest.Count < 2) throw new FormatException(".set: missing AScale/BScale tokens.");

        // 마지막 2개가 A/B 눈금
        p.AScale = ParseD(rest[^2]);
        p.BScale = ParseD(rest[^1]);

        var bands = rest.Take(rest.Count - 2).ToList();
        if (bands.Count % TokensPerBand != 0)
            throw new FormatException($".set: remaining token count({bands.Count}) not divisible by 9 (4+5 per band).");

        // 앞쪽 절반은 버니어 대역들, 뒤쪽 절반은 DEMON 대역들이다.
        int bandCount = bands.Count / TokensPerBand;
        int idx = 0;
        for (int i = 0; i < bandCount; i++)
        {
            p.VernierParameters.Add(new NbVernierParameter
            {
                VernierBand = ParseD(bands[idx++]),
                CenterFreq = ParseD(bands[idx++]),
                StartFreq = ParseD(bands[idx++]),
                EndFreq = ParseD(bands[idx++]),
            });
        }
        for (int i = 0; i < bandCount; i++)
        {
            p.DemonParameters.Add(new NbDemonParameter
            {
                DemonBand = ParseD(bands[idx++]),
                CenterFreq = ParseD(bands[idx++]),
                StartFreq = ParseD(bands[idx++]),
                EndFreq = ParseD(bands[idx++]),
                DisplayBand = ParseD(bands[idx++]),
            });
        }
        return p;
    }

    /// <summary>대역 앞의 고정 항목들.</summary>
    private static NbParameterSet ReadHead(TokenReader tr)
    {
        var p = new NbParameterSet
        {
            SamplingFreq = tr.NextInt(),
            LofarBand = tr.NextInt(),
            WindowName = tr.NextToken(),            // 예: KAISER-BESSEL
        };
        p.WindowKind = WindowKindOf(p.WindowName);
        p.KaiserBessel = tr.NextInt();
        p.Overlap = tr.NextInt();
        p.FftSizeFromFile = tr.NextInt();
        p.FftSizeEffective = EffectiveFftSize;
        p.NoiseNormalizationName = tr.NextToken();  // 예: S3PM
        p.NoiseNormalizationKind = NoiseNormalizationKindOf(p.NoiseNormalizationName);
        p.WindowSize = tr.NextInt();
        p.WindowGapSize = tr.NextInt();
        p.ShearingThreshold = tr.NextInt();
        p.LinearIntegrationTime = tr.NextDouble();
        p.LinearIntegrationNum = tr.NextInt();
        p.ExpIntegrationTime = tr.NextDouble();
        p.ExpIntegrationNum = tr.NextInt();
        return p;
    }

    private static double ParseD(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

    private static NbWindowKind WindowKindOf(string s) => s.Trim() switch
    {
        "KAISER-BESSEL" => NbWindowKind.KaiserBessel,
        "HAMMING" => NbWindowKind.Hamming,
        "HANNING" => NbWindowKind.Hanning,
        "BLACKMAN" => NbWindowKind.Blackman,
        _ => NbWindowKind.Unknown,
    };

    private static NbNoiseNormalizationKind NoiseNormalizationKindOf(string s) => s.Trim() switch
    {
        "S3PM" => NbNoiseNormalizationKind.S3pm,
        "S2PM" => NbNoiseNormalizationKind.S2pm,
        "TPM" => NbNoiseNormalizationKind.Tpm,
        "OTA" => NbNoiseNormalizationKind.Ota,
        _ => NbNoiseNormalizationKind.Unknown,
    };
}
