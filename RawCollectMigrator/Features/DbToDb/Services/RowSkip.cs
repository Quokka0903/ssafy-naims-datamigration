using RawCollectMigrator.Features.DbToDb.Models;

namespace RawCollectMigrator.Features.DbToDb.Services;

/// <summary>이 행을 건너뛰라는 신호(값 결정 불가 등).</summary>
internal sealed class RowSkip : Exception
{
    /// <summary>사유 분류(<see cref="SkipKind"/>). 게이트 자동 채점에 쓰인다.</summary>
    public string Category { get; }

    public RowSkip(string m, string category = SkipKind.Exception) : base(m) => Category = category;
}
