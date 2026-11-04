namespace RawCollectMigrator.Features.ExtractRaw.Models;

public sealed class ExtractOptions
{
    /// <summary>실제 INSERT 후 롤백한다.</summary>
    public bool DryRun { get; set; }

    /// <summary>PREC_SRC_SIG_NAME 이 이미 있으면 건너뛴다.</summary>
    public bool SkipDuplicates { get; set; } = true;

    /// <summary>이 크기를 넘는 WAV 는 제외(0이면 무제한).</summary>
    public long MaxWavBytes { get; set; } = 512L * 1024 * 1024;
}
