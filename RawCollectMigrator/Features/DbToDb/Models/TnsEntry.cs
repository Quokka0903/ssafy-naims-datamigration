namespace RawCollectMigrator.Features.DbToDb.Models;

/// <summary>tnsnames.ora 항목 한 건.</summary>
/// <param name="Alias">TNS 별칭(DSN 의 ServerName 과 대조된다).</param>
/// <param name="Host">ADDRESS 의 HOST.</param>
/// <param name="Port">ADDRESS 의 PORT(없으면 1521).</param>
/// <param name="Service">SERVICE_NAME 또는 SID.</param>
/// <param name="SourceFile">이 항목이 나온 파일 경로.</param>
public sealed record TnsEntry(string Alias, string Host, int Port, string Service, string SourceFile)
{
    public string Display => $"{Alias}   → {Host}:{Port}/{Service}";
}
