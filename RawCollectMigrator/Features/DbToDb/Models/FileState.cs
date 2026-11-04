namespace RawCollectMigrator.Features.DbToDb.Models;

public enum FileState
{
    /// <summary>DB가 참조하고 실제 파일도 있음.</summary>
    Found,
    /// <summary>DB가 참조하지만 파일이 없음 — 이관 시 해당 스니펫 데이터 유실.</summary>
    Missing,
    /// <summary>디스크에 있으나 DB가 참조하지 않음.</summary>
    Orphan
}
