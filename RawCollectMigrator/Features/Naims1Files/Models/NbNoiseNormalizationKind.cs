namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>정밀신호처리파라미터.set 의 잡음 정규화 방식.</summary>
public enum NbNoiseNormalizationKind
{
    S3pm = 0,
    S2pm = 1,
    Tpm = 2,
    Ota = 3,
    Unknown = 99,
}
