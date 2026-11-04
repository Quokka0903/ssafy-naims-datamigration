namespace RawCollectMigrator.Features.Collection.Models;

/// <summary>실행 옵션.</summary>
public sealed class MigrationOptions
{
    /// <summary>true 면 실제 INSERT 없이 검증만 수행하고 롤백한다.</summary>
    public bool DryRun { get; set; }

    /// <summary>RAW_SIG_NAME 이 이미 있는 임무폴더는 건너뛴다.</summary>
    public bool SkipDuplicates { get; set; } = true;

    // [NAIMS-ISSUE:WAV-SIZE-LIMIT] 대용량 WAV 건너뛰기 임계(512MB)
    /// <summary>이 크기를 넘는 WAV 는 건너뛴다(0이면 제한 없음). FILESTREAM 전체 로드 방식이라 메모리 보호용.</summary>
    public long MaxWavBytes { get; set; } = 512L * 1024 * 1024;
}
