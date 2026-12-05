namespace RawCollectMigrator.Features.DbToDb.Models;

// [NAIMS-ISSUE:GATE-METRICS] 스킵 사유 분류
/// <summary>스킵 사유 분류 상수. 게이트 채점이 이 문자열로 판정하므로 임의로 바꾸지 말 것.</summary>
internal static class SkipKind
{
    /// <summary>부모가 이번 실행에서 이관되지 않아 FK 를 채울 수 없음 — 데이터 구조 손실.</summary>
    public const string FkParentMissing = "FK-부모미이관";

    // [NAIMS-ISSUE:REUSED-PARENT-NO-ID] '부모가 없다' 와 '부모는 있는데 그 타겟 ID 를 모른다' 는
    //   원인도 조치도 다르다. 전자는 소스 데이터(고아 FK) 문제라 이관으로 못 고치고,
    //   후자는 도구 문제라 고칠 수 있다. 한 사유로 뭉뚱그리면 고칠 수 있는 것을
    //   "소스 탓"으로 오진하게 된다 — 실제로 재실행에서 HARMONICS 56건이 그렇게 묻혔다.
    public const string FkParentIdUnknown = "FK-부모ID미상";
    /// <summary>레거시 0("참조 없음")인데 타겟 부모에 0번 센티넬 행이 없음.</summary>
    public const string FkZeroSentinel = "FK-센티넬없음";
    /// <summary>계획에 선언되지 않은 REF_*_ID — 매핑 계획 수정 필요.</summary>
    public const string FkUndeclared = "FK-미선언";
    /// <summary>NOT NULL 인데 채울 값이 없음.</summary>
    public const string NotNull = "NOTNULL-값없음";
    /// <summary>값 결정 규칙 자체가 없음.</summary>
    public const string NoRule = "규칙없음";
    /// <summary>규칙은 있으나 구현되지 않음(미결 등).</summary>
    public const string RuleNotImplemented = "규칙미구현";
    // [NAIMS-ISSUE:MANUAL-FK] 사람이 명시적으로 버리기로 한 행 — 사고가 아니라 결정이다.
    //   자동 스킵과 같은 칸에 세면 "고칠 것" 과 "이미 판단한 것" 이 뒤섞인다.
    /// <summary>사용자가 해결 창에서 '버림'으로 지정.</summary>
    public const string ManualDiscard = "사용자-버림";
    /// <summary>소스 값을 타겟 타입으로 변환할 수 없음(Oracle 소스에서 빈발).</summary>
    public const string TypeCast = "타입변환";
    /// <summary>참조 파일(.wav/.grm/이미지)이 없어 blob 을 채우지 못함 — 자료 문제이지 코드 문제가 아니다.</summary>
    public const string MissingFile = "파일없음";
    /// <summary>분류되지 않은 예외.</summary>
    public const string Exception = "예외";

    // [NAIMS-ISSUE:TABLE-FAILURE-GATE] 행 하나가 아니라 <b>테이블 전체</b>가 이관되지 않은 경우.
    //   예전에는 이 경우가 TableResult.Errors 표본 한 줄로만 남고 사유 분류가 없어, 사유 분류로 판정하는 게이트가
    //   못 잡았다 — 그 표가 통째로 빠진 채 커밋 승인이 가능했다(오류 표본 수는 「참고」일 뿐 차단이 아니다).
    /// <summary>테이블 전체 실패 — 계획 오류(소스 컬럼·타겟 스키마 없음 등) 또는 소스 읽기·기타 예기치 않은 예외.</summary>
    public const string TableFailed = "테이블-실패";
}
