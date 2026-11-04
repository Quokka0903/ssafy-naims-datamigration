namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>부모별 타겟 자식 수와, 자식이 딱 1건일 때 그 자식의 RECORD_ID.</summary>
internal readonly record struct ChildStat(long Count, long OnlyId);
