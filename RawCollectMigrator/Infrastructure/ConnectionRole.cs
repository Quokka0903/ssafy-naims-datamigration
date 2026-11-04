namespace RawCollectMigrator.Infrastructure;

/// <summary>기억해 둔 접속이 어느 자리에 쓰이는지.</summary>
public enum ConnectionRole
{
    /// <summary>적재 대상 NAIMS2(항상 MsSQL 다이렉트).</summary>
    Target,
    /// <summary>읽는 곳 — 구 NAIMS.</summary>
    Source,
}
