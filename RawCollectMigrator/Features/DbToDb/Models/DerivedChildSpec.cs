namespace RawCollectMigrator.Features.DbToDb.Models;

// [NAIMS-ISSUE:DERIVED-CHILD] 부모 INSERT 직후 만들어 넣는 파생 자식행
/// <summary>
/// 부모 행을 넣은 직후, 그 RECORD_ID 를 FK 로 자동 생성해 넣는 자식 테이블.
///
/// 소스 DB 에 대응 테이블이 없어 "이관"이 아니라 "산출"이 필요한 경우에 쓴다.
/// 현재 용도: STD_AI_SNIPPET → STD_AI_SPECTROGRAM (레거시엔 스펙트로그램이 없어
/// 스니펫 원음에서 생성해 넣는다. 기준식별은 이 자식 1행이 있어야 스니펫을 전시한다.)
/// </summary>
/// <param name="TargetTable">자식 타겟 테이블.</param>
/// <param name="ParentFkColumn">부모 RECORD_ID 를 담을 자식 FK 컬럼.</param>
public sealed record DerivedChildSpec(string TargetTable, string ParentFkColumn);
