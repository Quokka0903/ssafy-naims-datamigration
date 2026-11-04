namespace RawCollectMigrator.Features.DbToDb.Models;

public enum MappingStatus
{
    /// <summary>이름이 그대로 일치.</summary>
    Exact,
    /// <summary>규칙/별칭으로 매칭됨 (이름은 다르지만 대응 확정).</summary>
    Renamed,
    /// <summary>소스에만 존재 — 이관 시 버려지거나 수동 결정 필요.</summary>
    SourceOnly,
    /// <summary>타겟에만 존재 — 기본값/NULL/신규 산출 필요.</summary>
    TargetOnly
}
