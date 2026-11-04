namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>이관 실행 방식.</summary>
public enum RunMode
{
    /// <summary>INSERT 를 실행하지 않고 계획만 세운다 (SQL 미실행).</summary>
    DryRun,
    /// <summary>실제 INSERT 를 트랜잭션 안에서 실행하고 마지막에 롤백 — 실 경로 안전 검증.</summary>
    Trial,
    /// <summary>실제 INSERT 를 실행하고 커밋 — 진짜 이관.</summary>
    Commit,
}
