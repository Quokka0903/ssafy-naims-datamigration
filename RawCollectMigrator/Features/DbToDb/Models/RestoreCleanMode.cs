namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// 재적재 전 대상 스키마 정리 방식. classic imp 는 append(INSERT) 전용이라 재실행 중복을 막으려면 선정리가 필요하다.
/// (Data Pump 는 table_exists_action=replace 로 자체 멱등이므로 보통 None 으로 둔다.)
/// </summary>
public enum RestoreCleanMode
{
    /// <summary>정리 안 함. 빈 스키마에 첫 복구할 때. (classic 재실행 시 중복 위험)</summary>
    None,
    /// <summary>대상 스키마의 기존 테이블을 TRUNCATE(구조 유지, 행만 비움). 권한이 약할 때 안전.</summary>
    TruncateTargetTables,
    /// <summary>대상 스키마의 기존 테이블을 DROP(구조까지 제거). recovery.bat 의 dropdb.txt 와 동일 — imp 가 DDL 로 재생성.</summary>
    DropTargetTables
}
