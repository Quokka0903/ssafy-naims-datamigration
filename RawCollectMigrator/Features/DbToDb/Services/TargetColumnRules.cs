using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>타겟 컬럼 종류 판정과 안전 채움값(이관 경로 공용).</summary>
internal static class TargetColumnRules
{
    /// <summary>타겟 컬럼 타입에 맞는 안전 placeholder (삭제 예정 NOT NULL 컬럼 채움용).</summary>
    internal static object ZeroFor(TargetColumn tc) => tc.DataType.ToLowerInvariant() switch
    {
        "int" or "smallint" or "tinyint" => 0,
        "bigint" => 0L,
        "bit" => false,
        "real" => 0f,
        "float" or "decimal" or "numeric" => 0d,
        "datetime" or "datetime2" or "date" => DateTime.Now,
        "varbinary" or "binary" => Array.Empty<byte>(),
        _ => "",
    };

    /// <summary>컬럼명이 REF_*_ID 형태의 참조 FK 컬럼인지 판정(미선언 FK 오염 방어에 사용).</summary>
    internal static bool IsRefIdColumn(string n) =>
        n.StartsWith("REF_", StringComparison.OrdinalIgnoreCase)
        && n.EndsWith("_ID", StringComparison.OrdinalIgnoreCase);

    /// <summary>컬럼명이 시스템 관리 컬럼(RECORD_ID·ROWGUID·DELETED 등)인지 판정 — 임의 채움 대상에서 제외.</summary>
    internal static bool IsSystemColumn(string n) => n.ToUpperInvariant() is
        "RECORD_ID" or "ROWGUID" or "CHNG_DATETIME" or "DELETED" or "IS_LEGACY" or "IS_TRAINING";
}
