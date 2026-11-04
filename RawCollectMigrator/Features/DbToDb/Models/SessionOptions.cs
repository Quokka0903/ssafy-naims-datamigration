namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>세션 실행 옵션(원버튼 동작 조정).</summary>
public sealed class SessionOptions
{
    /// <summary>[3] DryRun 단계를 수행할지. 끄면 Trial 로 바로 간다(읽기 검증은 Trial 이 포함).</summary>
    public bool RunDryRun { get; init; } = true;

    /// <summary>스킵률 경고 임계(0.01 = 1%).</summary>
    public double SkipRateWarnThreshold { get; init; } = 0.01;

    // [찾기:멱등재검증]
    /// <summary>
    /// Commit 후 Trial 을 한 번 더 돌려 "적재 0 / 재사용 전량"인지 확인할지.
    /// 멱등이 실제로 걸렸는지 증명하는 가장 확실한 방법이지만, INSERT 후 롤백이라
    /// 타겟 IDENTITY 시퀀스를 한 번 더 소비한다. 기본은 끔.
    /// </summary>
    public bool VerifyIdempotencyByRerun { get; init; }
}
