namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>정밀신호처리파라미터.set 의 창 함수.</summary>
public enum NbWindowKind
{
    KaiserBessel = 0,
    Hamming = 1,
    Hanning = 2,
    Blackman = 3,
    Unknown = 99,
}
