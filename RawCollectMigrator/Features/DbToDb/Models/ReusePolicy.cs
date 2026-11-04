namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>기존 타겟 행을 재사용할지 판단하는 정책.</summary>
public enum ReusePolicy
{
    /// <summary>항상 새로 INSERT.</summary>
    InsertAlways,

    /// <summary>
    /// 자연키가 일치하는 행이 타겟에 이미 있으면 그 RECORD_ID 를 재사용하고 INSERT 를 건너뛴다.
    /// (사용자 지시: "이미 있는 국가는 재사용해")
    /// </summary>
    ReuseByNaturalKey
}
