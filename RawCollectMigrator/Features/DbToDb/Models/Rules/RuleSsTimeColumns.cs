namespace RawCollectMigrator.Features.DbToDb.Models.Rules;

// [찾기:시각열]
/// <summary>
/// 발췌 단주기 이벤트·세그먼트의 <b>시각 열 꼴</b>(JSON <c>ssTimeColumns</c>).
///
/// <para>2026-11-05 에 NAIMS2 가 자정 offset μs 열을 지우고 절대 시각 <c>datetime2(7)</c> 열로 바꿨다
/// (<c>dbdd_align_261105/50_DropLegacyTimeColumns.sql</c>). <b>세대 프로브로는 이것을 가릴 수 없다</b> —
/// 묶음 1~7 프로브(거리 m · SONAR_KIND · OPERATION_STATE · ASSIGN_PRECISE)는 이 삭제를 보지 않으므로
/// "Final1 인데 옛 열이 아직 있는" 중간 상태가 실재할 수 있다. 그래서 <b>열 실재를 직접 잰다.</b></para>
///
/// <para>어느 쪽 이름을 쓸지 코드에 박으면, 박은 쪽이 아닌 환경에서 INSERT 자체가 실패한다 —
/// 11-04 의 <c>PROCESSING_STATE → OPERATION_STATE</c> 사고와 같은 유형이다.</para>
/// </summary>
public sealed class RuleSsTimeColumns
{
    /// <summary>이 규약이 적용되는 표(이벤트·세그먼트).</summary>
    public List<string> Tables { get; set; } = new();

    /// <summary>절대 시각 열 이름 [시작, 끝] — datetime2(7).</summary>
    public List<string> Absolute { get; set; } = new();

    /// <summary>자정 기준 offset μs 열 이름 [시작, 끝] — bigint. 2026-11-05 에 삭제된 쪽.</summary>
    public List<string> DayOffsetMicros { get; set; } = new();

    /// <summary>선언이 성립하는지(표 1개 이상 · 이름 각 2개). 아니면 프로브를 돌리지 않는다.</summary>
    public bool IsComplete =>
        Tables.Count > 0 && Absolute.Count == 2 && DayOffsetMicros.Count == 2;
}
