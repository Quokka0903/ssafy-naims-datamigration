using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>
/// <see cref="BlankKeyFallback"/> 가 한 행에 적용되는지 판정한다. 적용 조건은 하나다 —
/// 지정한 키 컬럼의 정규화된 값이 <b>빈 문자열</b>(공백 패딩뿐이던 값)일 때. NULL 은 해당하지 않는다
/// (NULL 은 값이 없는 것이지 빈 이름이 아니며, 종전처럼 대조하지 않고 INSERT 한다).
/// </summary>
internal static class BlankKeyFallbackRule
{
    internal static BlankKeyFallback? Applies(TablePlan plan, IEnumerable<(string Key, object? Val)> keyValues)
    {
        if (plan.BlankKeyFallback is not { } fb) return null;
        foreach (var (key, val) in keyValues)
            if (key.Equals(fb.Column, StringComparison.OrdinalIgnoreCase) && val is string { Length: 0 })
                return fb;
        return null;
    }
}
