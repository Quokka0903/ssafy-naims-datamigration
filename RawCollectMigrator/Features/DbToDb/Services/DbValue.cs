using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>DB 값 · 문자열의 작은 변환 도우미(이관 경로 공용).</summary>
internal static class DbValue
{
    internal static bool IsNumeric(object? v) =>
        v is byte or sbyte or short or ushort or int or uint or long or ulong
          or float or double or decimal;

    /// <summary>문자열을 최대 <paramref name="n"/>자로 자르고 넘치면 말줄임표를 붙인다(오류 메시지용).</summary>
    /// <param name="s">원본 문자열(null/빈 값이면 "").</param>
    /// <param name="n">유지할 최대 글자 수.</param>
    /// <returns>절단된 문자열.</returns>
    internal static string Trunc(string? s, int n) =>
        string.IsNullOrEmpty(s) ? "" : (s.Length <= n ? s : s[..n] + "…");

    /// <summary>플래그 문자열을 정수로. 숫자면 그대로, 아니면 T/Y→1 그 외 0 (레거시 DELETED='T' 방어).</summary>
    internal static int FlagToInt(string s)
    {
        s = s.Trim();
        if (int.TryParse(s, out var n)) return n;
        return s.Length > 0 && (s[0] is 'T' or 't' or 'Y' or 'y') ? 1 : 0;
    }

    /// <summary>타겟 컬럼이 수치형(int·bigint·real·float·decimal 등)인지 판정.</summary>
    internal static bool IsNumeric(TargetColumn tc) => tc.DataType.ToLowerInvariant() is
        "int" or "smallint" or "tinyint" or "bigint" or "real" or "float" or "decimal" or "numeric";

    /// <summary>DB 값이 "값 없음"인지. 단위 변환에서 NULL 을 0 으로 뭉개지 않기 위해 쓴다.</summary>
    internal static bool IsNull(object? v) => v is null or DBNull;

    /// <summary>임의 값을 long 으로 안전 변환. null/DBNull 또는 파싱 실패 시 0(참조 없음 sentinel).</summary>
    internal static long ToLong(object? v)
    {
        if (v == null || v is DBNull) return 0;
        return long.TryParse(Convert.ToString(v), out var l) ? l : 0;
    }
}
