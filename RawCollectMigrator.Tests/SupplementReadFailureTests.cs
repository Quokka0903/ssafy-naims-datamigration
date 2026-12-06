using System.IO;
using Microsoft.Data.SqlClient;
using RawCollectMigrator.Features.Collection.Services;
using RawCollectMigrator.Features.DbToDb.Models;
using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 보조정보.alg 를 못 읽으면 폴더를 「완료」로 남기지 않는다. 읽기 실패를 0 으로 삼키면 SUPPLEMENT 없이 폴더가 완료되고,
/// 같은 임무폴더 이름 중복 건너뛰기 때문에 재실행해도 영영 채워지지 않는다. DB 는 건드리기 전에 파일부터 읽으므로
/// 연결 없이 시험할 수 있다.
/// </summary>
public sealed class SupplementReadFailureTests
{
    [Fact]
    public async Task Unreadable_alg_throws_with_the_path_instead_of_reporting_zero_rows()
    {
        var missing = Path.Combine(Path.GetTempPath(), "naims_no_such_" + Guid.NewGuid().ToString("N"), "보조정보.alg");
        using var conn = new SqlConnection();
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            CollectionRowInserter.InsertSupplementAsync(conn, null!, 1, missing, null,
                TargetProfile.ForGeneration(SchemaGeneration.Final1), CancellationToken.None));
        Assert.Contains(missing, ex.Message);
        Assert.NotNull(ex.InnerException);
    }

    [Fact]
    public async Task Cancellation_is_not_rewrapped_as_a_read_failure()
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
