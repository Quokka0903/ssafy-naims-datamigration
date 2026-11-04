namespace RawCollectMigrator.Features.ExtractRaw.Models;

/// <summary>발췌 원음 자료 종류.</summary>
public enum ExtractKind
{
    /// <summary>협대역: Signal.wav 1개 + 보조정보.alg.</summary>
    NarrowBand,
    /// <summary>단주기: Signal_*.wav N개 + SPSlist.txt + 이벤트리스트.lst + 보조정보.alg.</summary>
    ShortPeriod
}
