using RawCollectMigrator.Features.DbToDb;

namespace RawCollectMigrator.Features.Startup;

/// <summary>연결 탐색 창에서 고른 소스 · 타겟. 고르지 않은 쪽은 null.</summary>
public sealed record DiscoveredEndpoints(
    (DbProviderKind Kind, DbConnectionMode Mode, string ConnStr)? Source,
    string? Target);
