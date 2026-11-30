namespace RawCollectMigrator.Features.DbToDb.Models;

// [찾기:시각열]
/// <summary>
/// 발췌 단주기 이벤트·세그먼트 표가 가진 <b>시각 열의 꼴</b>. 타겟마다 실측해서 정한다
/// (<c>TargetProfile.SsTimeColumnsFor</c>) — 세대 프로브로는 가릴 수 없다.
/// </summary>
public enum SsTimeColumnKind
{
    /// <summary>절대 시각 <c>START/END_DATETIME</c>(datetime2(7))만 있다 — 2026-11-05 이후.</summary>
    Absolute,

    /// <summary>자정 기준 offset μs <c>START/END_MICROSEC</c>(bigint)만 있다 — 삭제 전.</summary>
    DayOffsetMicros,

    /// <summary>
    /// 둘 다 있다 — 절대 열을 넣고 옛 열을 아직 지우지 않은 <b>중간 상태</b>다.
    ///
    /// <para><b>이관하지 않고 중단한다.</b> 유니크 인덱스가 삭제 전에는 <c>START_MICROSEC</c>,
    /// 뒤에는 <c>START_DATETIME</c> 에 걸려 있어 어느 한쪽만 채우면 나머지 한쪽에서
    /// 중복 키(또는 NOT NULL 위반)로 실패한다. 어느 쪽이 정본인지는 스키마만 보고 알 수 없으므로
    /// <b>가정하지 않는다</b> — 세대가 섞였을 때와 같은 태도다(<c>schemaGeneration.onMixed = fail</c>).
    /// 해결은 NAIMS2 의 <c>dbdd_align_261105/50_DropLegacyTimeColumns.sql</c> 을 끝까지 적용하는 것이다
    /// (그 스크립트가 쌍마다 값 이전을 검증한 뒤 옛 열을 지운다).</para>
    /// </summary>
    Both,
}
