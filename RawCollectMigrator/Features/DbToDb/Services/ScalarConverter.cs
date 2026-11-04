using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Infrastructure;
using static RawCollectMigrator.Features.DbToDb.Services.DbValue;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>소스 스칼라 값을 타겟 컬럼 타입으로 캐스팅한다(이관 경로 공용, 상태 없음).</summary>
internal static class ScalarConverter
{
    // ── 값 변환 유틸 ──────────────────────────────────────────────
    // [NAIMS-ISSUE:TYPE-CAST-SKIP] Oracle 타입 변환 실패로 행 스킵
    /// <summary>
    /// 원본 스칼라 값을 타겟 컬럼 타입에 맞게 캐스팅한다(문자열 플래그→정수, 길이 초과 문자열 절단 등).
    /// null/DBNull 은 DBNull 로, varbinary 등 미지원 타입은 원본 그대로 통과시킨다.
    /// 변환 실패는 조용히 넘기지 않고 <see cref="RowSkip"/> 로 이 행을 스킵하며 정확한 사유를 남긴다
    /// (특히 Oracle 소스는 타입 강제가 MsSQL 과 달라 이 경로가 중요).
    /// </summary>
    /// <param name="raw">소스에서 읽은 원본 값.</param>
    /// <param name="tc">대상 타겟 컬럼(타입·최대 길이 참조).</param>
    /// <returns>타겟 타입으로 변환된 값(또는 DBNull).</returns>
    internal static object? ConvertScalar(object? raw, TargetColumn tc)
    {
        if (raw == null || raw is DBNull) return DBNull.Value;
        try
        {
            return ConvertByType(raw, tc);
        }
        catch (Exception ex)
        {
            // 변환 실패를 조용히 원본 통과시키면 잘못된 값이 적재되거나 SQL 단에서
            // 원인 불명 오류가 난다. 행을 스킵하고 정확한 사유를 남긴다.
            // (Oracle 소스는 타입 강제가 MsSQL 과 달라 이 경로가 특히 중요하다)
            throw new RowSkip(
                $"{tc.Name}: '{Trunc(Convert.ToString(raw), 40)}' → {tc.DataType} 변환 실패 ({ex.Message})",
                SkipKind.TypeCast);
        }
    }

    /// <summary>타겟 타입별 캐스팅 본체. 실패는 예외로 올린다(호출부가 행 스킵으로 바꾼다).</summary>
    private static object ConvertByType(object raw, TargetColumn tc)
    {
        var type = tc.DataType.ToLowerInvariant();
        if (TryConvertNumeric(raw, type, out var number)) return number;
        switch (type)
        {
            case "datetime": case "datetime2": case "date":
                return raw is DateTime dt ? dt : DateTime.Parse(Convert.ToString(raw)!);
            case "varchar": case "nvarchar": case "char": case "nchar":
                // [NAIMS-ISSUE:CHAR-PADDING] 최종 방어선. 소스 읽기(ReadSourceRowsAsync)에서
                //   이미 정규화되지만, 여기로는 고정 기본값·규칙 산출값·파일 제공자 산출값처럼
                //   소스를 거치지 않은 문자열도 들어온다. 타겟에 문자열이 실리는 마지막 지점이므로
                //   한 번 더 통과시킨다 — 절단 전에 떼야 폭을 낭비하지 않는다.
                var s = LegacyText.Normalize(Convert.ToString(raw));
                if (tc.MaxLength > 0 && s.Length > tc.MaxLength) s = s.Substring(0, tc.MaxLength);
                return s;
            default:
                return raw;   // varbinary 등은 그대로
        }
    }

    /// <summary>정수 · 비트 · 실수 타입 캐스팅. 문자열 플래그('T'/'Y')는 정수로 읽는다. 수치 타입이 아니면 false.</summary>
    private static bool TryConvertNumeric(object raw, string type, out object value)
    {
        switch (type)
        {
            case "int": case "smallint": case "tinyint":
                value = raw is string si ? FlagToInt(si) : Convert.ToInt32(raw); return true;
            case "bigint":
                value = raw is string sl ? (long)FlagToInt(sl) : Convert.ToInt64(raw); return true;
            case "bit":
                value = raw is string sb ? FlagToInt(sb) != 0 : Convert.ToBoolean(raw); return true;
            case "real":
                value = Convert.ToSingle(raw); return true;
            case "float": case "decimal": case "numeric":
                value = Convert.ToDouble(raw); return true;
            default:
                value = raw; return false;
        }
    }
}
