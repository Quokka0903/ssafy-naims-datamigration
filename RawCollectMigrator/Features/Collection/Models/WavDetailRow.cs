namespace RawCollectMigrator.Features.Collection.Models;

/// <summary>
/// 확장 상세영역에 뿌리는 WAV 파일 한 건.
/// </summary>
public sealed class WavDetailRow
{
    public string FileName { get; init; } = "";
    public string FullPath { get; init; } = "";
    public long SizeBytes { get; init; }
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public int BitsPerSample { get; init; }
    public float AudioLengthSec { get; init; }

    public string SizeText => FormatBytes(SizeBytes);
    public string HeaderText => SampleRate > 0
        ? $"{SampleRate:N0} Hz / {Channels}ch / {BitsPerSample}bit"
        : "(헤더 읽기 실패)";
    public string AudioLengthText
    {
        get
        {
            if (AudioLengthSec <= 0) return "-";
            if (AudioLengthSec < 60) return $"{AudioLengthSec:F1} s";
            int m = (int)(AudioLengthSec / 60);
            float s = AudioLengthSec - m * 60;
            return $"{m}m {s:F1}s";
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024:F1} MB";
        return $"{bytes / 1024.0 / 1024 / 1024:F2} GB";
    }
}
