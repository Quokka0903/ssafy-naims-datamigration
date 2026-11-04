using System.IO;
using RawCollectMigrator.Features.DbToDb.Services.Spectrogram;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>스펙트로그램 생성기의 WAV 해독(PCM 8/16/24/32 · float32, 다채널 평균)과 STFT 모양을 합성 WAV 로 확인한다.</summary>
public sealed class ManagedStftSpectrogramGeneratorTests : IDisposable
{
    private const int Rate = 8000;
    private const int FrameSize = 2048;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "stft_" + Guid.NewGuid().ToString("N"));

    public ManagedStftSpectrogramGeneratorTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 임시 폴더 정리 실패는 무시 */ }
    }

    /// <summary>주파수 hz 사인파 WAV 를 쓴다. 앞에 홀수 길이 청크를 넣어 RIFF 정렬 채움도 지나가게 한다.</summary>
    private string WriteSine(string name, short format, short channels, short bits, double hz, int samples)
    {
        var path = Path.Combine(_dir, name);
        using var bw = new BinaryWriter(File.Create(path));
        int bytesPerSample = bits / 8;
        int dataLen = samples * channels * bytesPerSample;
        bw.Write(0x46464952u); bw.Write(0u); bw.Write(0x45564157u);   // RIFF ? WAVE
        bw.Write(0x74786562u); bw.Write(3u); bw.Write(new byte[] { 1, 2, 3, 0 });   // "bext" 3바이트 + 채움 1
        bw.Write(0x20746d66u); bw.Write(16u);                          // fmt
        bw.Write(format); bw.Write(channels); bw.Write(Rate);
        bw.Write(Rate * channels * bytesPerSample); bw.Write((short)(channels * bytesPerSample)); bw.Write(bits);
        bw.Write(0x61746164u); bw.Write((uint)dataLen);                // data
        for (int i = 0; i < samples; i++)
        {
            double v = 0.5 * Math.Sin(2 * Math.PI * hz * i / Rate);
            for (int c = 0; c < channels; c++) WriteSample(bw, format, bits, c == 0 ? v : v * 0.5);
        }
        return path;
    }

    private static void WriteSample(BinaryWriter bw, short format, short bits, double v)
    {
        switch (bits)
        {
            case 8: bw.Write((byte)(128 + (int)(v * 127))); break;
            case 16: bw.Write((short)(v * 32767)); break;
            case 24:
                int x = (int)(v * 8388607);
                bw.Write((byte)x); bw.Write((byte)(x >> 8)); bw.Write((byte)(x >> 16));
                break;
            default:
                if (format == 3) bw.Write((float)v); else bw.Write((int)(v * 2147483647));
                break;
        }
    }

    /// <summary>프레임 하나에서 크기가 가장 큰 빈.</summary>
    private static int PeakBin(SpectrogramResult r, int frame)
    {
        int best = 0;
        for (int j = 1; j < r.BinCount; j++)
            if (r.Amplitude[frame * r.BinCount + j] > r.Amplitude[frame * r.BinCount + best]) best = j;
        return best;
    }

    [Theory]
    [InlineData((short)1, (short)1, (short)8)]
    [InlineData((short)1, (short)2, (short)16)]
    [InlineData((short)1, (short)1, (short)24)]
    [InlineData((short)1, (short)2, (short)32)]
    [InlineData((short)3, (short)1, (short)32)]
    public void Generate_SineWave_PeaksAtItsFrequency(short format, short channels, short bits)
    {
        // 빈 간격 = 8000 / 2048 ≈ 3.906 Hz → 1000 Hz 는 256번 빈
        var path = WriteSine($"sine_{format}_{channels}_{bits}.wav", format, channels, bits, 1000, FrameSize * 3);

        var r = new ManagedStftSpectrogramGenerator().Generate(path, FrameSize);

        Assert.Equal(ManagedStftSpectrogramGenerator.TargetBins, r.BinCount);
        Assert.Equal((FrameSize * 3 - FrameSize) / (FrameSize / 2) + 1, r.FrameCount);   // hop = 절반
        Assert.Equal(r.FrameCount * r.BinCount, r.Amplitude.Length);
        Assert.Equal(800f * Rate / FrameSize, r.EndFreq, 3);
        Assert.Equal((float)Rate / (FrameSize / 2), r.FramePerSec, 3);
        Assert.InRange(PeakBin(r, 1), 255, 257);
    }

    [Fact]
    public void Generate_NotWave_Throws()
    {
        var path = Path.Combine(_dir, "bad.wav");
        File.WriteAllBytes(path, new byte[64]);
        Assert.Throws<InvalidDataException>(() => new ManagedStftSpectrogramGenerator().Generate(path, FrameSize));
    }

    [Fact]
    public void Generate_ShorterThanOneFrame_IsEmpty()
    {
        var path = WriteSine("short.wav", 1, 1, 16, 1000, FrameSize - 1);
        Assert.True(new ManagedStftSpectrogramGenerator().Generate(path, FrameSize).IsEmpty);
    }
}
