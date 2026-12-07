using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.Collection.Services;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 보조정보.alg 를 못 읽어도 없는 채로 이관한다(2026-12-06 사용자 결정 D1 — 485c622 의 「실패로 남김」을 되돌림).
/// 읽기 실패는 0 건이고 폴더는 완료되며, 취소는 삼키지 않는다. DB 는 건드리기 전에 파일부터 읽으므로 연결 없이 시험할 수 있다.
/// </summary>
public sealed class SupplementReadFailureTests
{
    [Fact]
    public async Task Unreadable_alg_is_migrated_as_no_supplement_not_as_a_failed_folder()
    {
        var missing = Path.Combine(Path.GetTempPath(), "naims_no_such_" + Guid.NewGuid().ToString("N"), "보조정보.alg");
        using var conn = new SqlConnection();
        var n = await CollectionRowInserter.InsertSupplementAsync(conn, null!, 1, missing, null,
            TargetProfile.ForGeneration(SchemaGeneration.Final1), CancellationToken.None);
        Assert.Equal(0, n);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed_as_a_read_failure()
    {
        var file = Path.GetTempFileName();
        try
        {
            using var conn = new SqlConnection();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                CollectionRowInserter.InsertSupplementAsync(conn, null!, 1, file, null,
                    TargetProfile.ForGeneration(SchemaGeneration.Final1), cts.Token));
        }
        finally { File.Delete(file); }
    }
}
