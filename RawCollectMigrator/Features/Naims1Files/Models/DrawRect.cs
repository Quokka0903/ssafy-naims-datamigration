namespace RawCollectMigrator.Features.Naims1Files.Models;

/// <summary>MFC CRect(4바이트 정수 4개).</summary>
public readonly record struct DrawRect(int Left, int Top, int Right, int Bottom);
