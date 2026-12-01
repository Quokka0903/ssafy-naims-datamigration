namespace RawCollectMigrator.Features.DbToDb.Services;

// [찾기:음원구간]
/// <summary>
/// 스니펫 <b>음원 구간 시각 열</b>의 이름 규약. 값 산출은
/// <see cref="SnippetContentProvider"/> 가 한다(이 자리는 이름 판정만 맡는다).
///
/// <para>2026-11-05 에 옛 단위 열 <c>A_START/END_MILLISEC</c>(NB)·<c>A_START/END_MICROSEC</c>(AI·TR)이
/// 삭제되고 절대 시각 <c>datetime2(7)</c> 열로 바뀌었다. <b>이름이 표마다 다르다</b> —
/// NB 는 <c>A_START_DATETIME</c>, AI·TR 은 <c>A_START_DATETIME_KST</c> 다. 비대칭이지만 타겟이
/// 그렇게 생겼으므로 그대로 받는다.</para>
/// </summary>
internal static class SnippetAudioRegion
{
    /// <summary>음원 구간 시각 열인가(NB · AI·TR 양쪽 이름).</summary>
    internal static bool IsColumn(string column) => column.ToUpperInvariant() switch
    {
        "A_START_DATETIME" or "A_END_DATETIME" or
        "A_START_DATETIME_KST" or "A_END_DATETIME_KST" => true,
        _ => false,
    };

    /// <summary>시작 쪽 열인가(끝 쪽이면 false). <see cref="IsColumn"/> 가 참인 이름만 넘긴다.</summary>
    internal static bool IsStart(string column) =>
        column.StartsWith("A_START", StringComparison.OrdinalIgnoreCase);
}
