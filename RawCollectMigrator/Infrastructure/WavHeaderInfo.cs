namespace RawCollectMigrator.Infrastructure;

public readonly record struct WavHeaderInfo(int SampleRate, int Channels, int BitsPerSample, float AudioLengthSec)
{
    public bool IsValid => SampleRate > 0 && Channels > 0 && BitsPerSample > 0;
}
