namespace RawCollectMigrator.Features.ExtractRaw;

/// <summary>
/// 예외를 InnerException 까지 펼쳐 문자열로 만든다.
/// TypeInitializationException 처럼 바깥 메시지만으로는 원인을 알 수 없는 경우가 있어
/// 전 계층을 이어 붙여 진단 정보를 잃지 않게 한다.
/// </summary>
public static class ExceptionText
{
    /// <summary>
    /// 예외 체인을 바깥→안쪽(InnerException) 순으로 순회하며 "[타입] 메시지" 를 이어 붙인다.
    /// 중복 라인은 한 번만 넣어 같은 메시지가 반복되는 것을 막는다.
    /// </summary>
    /// <param name="ex">펼칠 최상위 예외.</param>
    /// <returns>' ↳ ' 로 연결된 전 계층 진단 문자열.</returns>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            var line = $"[{e.GetType().Name}] {e.Message}";
            if (!parts.Contains(line)) parts.Add(line);
        }
        return string.Join("\n  ↳ ", parts);
    }
}
