namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>
/// 복합 자연키 대조의 <b>빈 이름 대체 규칙</b>.
/// <see cref="Column"/> 의 값이 빈 문자열(레거시 CHAR 고정폭 공백 패딩을 정규화한 결과)인 행에 한해,
/// 그 행의 다른 키 컬럼도 빈 문자열이면 빈 문자열로 대조하고, <see cref="ExtraColumns"/> 를 키에 더한다.
/// 이름이 있는 행의 대조는 그대로다 — 전 행에 더하면 이미 재사용되던 행이 새 행으로 들어가 중복이 늘어난다.
/// 근거: PULSE_SEGMENTS 의 SEGMENT_NAME 이 공백 16칸인 소스 4행은 키가 비어 대조를 건너뛰어(DEDUP-NULL-COLLAPSE)
/// 재실행마다 다시 INSERT 됐고, 가드를 풀면 서로 다른 행이 한 행으로 뭉개졌다(제원이 같고 변경시각만 다르다).
/// </summary>
/// <param name="Column">비어 있으면 대체 규칙이 켜지는 키 컬럼(타겟 컬럼명).</param>
/// <param name="ExtraColumns">대체 규칙에서 키에 더하는 타겟 컬럼들(예: 변경시각). 값이 비면 대조하지 않는다.</param>
public sealed record BlankKeyFallback(string Column, IReadOnlyList<string> ExtraColumns);
