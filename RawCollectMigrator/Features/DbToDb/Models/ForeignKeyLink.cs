namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>테이블 하나가 부모 테이블을 참조하는 외래키 한 건.</summary>
/// <param name="SourceColumn">소스 테이블의 FK 컬럼 (예: CLASS_ID)</param>
/// <param name="ParentSourceTable">부모 소스 테이블 (예: CLASSES)</param>
/// <param name="TargetColumn">타겟의 대응 FK 컬럼 (예: REF_STD_CLASSES_ID)</param>
/// <param name="Optional">부모가 없어도 NULL 로 넣고 진행할지</param>
public sealed record ForeignKeyLink(
    string SourceColumn,
    string ParentSourceTable,
    string TargetColumn,
    bool Optional = true);
