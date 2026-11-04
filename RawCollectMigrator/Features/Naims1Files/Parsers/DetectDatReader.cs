using System.IO;
using System.Text;

namespace RawCollectMigrator.Features.Naims1Files.Parsers;

/// <summary>수집원음 협대역 탐지 값(Signal_NN_NNN_Detect.dat) 판독 — 리틀엔디언 float32 의 나열이다.</summary>
public static class DetectDatReader
{
    /// <summary>값 전부를 읽는다. 파일이 없으면 빈 배열, 길이가 4의 배수가 아니면 InvalidDataException.</summary>
    public static float[] Read(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return Array.Empty<float>();
        if (fi.Length % 4 != 0)
            throw new InvalidDataException($"Detect.dat length must be multiple of 4. len={fi.Length}");

        int n = checked((int)(fi.Length / 4));
        var arr = new float[n];
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: false);
        for (int i = 0; i < n; i++)
            arr[i] = br.ReadSingle();
        return arr;
    }
}
