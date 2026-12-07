using RawCollectMigrator.Features.DbToDb.Services;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 커밋 뒤 사후 검증이 타겟 질의 실패를 삼키던 문제. 예전에는 시간 초과·권한·연결 끊김으로 검사가 실행되지 못해도
/// 아무 줄도 남기지 않아 「문제 없음」과 구별되지 않았다. 이제 「확인하지 못함」은 검증 문제로 올라온다.
/// (타겟에 표·컬럼이 없는 경우 SQL 207·208 만 정상적인 건너뜀이다 — SqlException 은 시험에서 만들 수 없어 코드 읽기로 확인.)
/// </summary>
public sealed class VerifyQueryFailureTests
{
    [Fact]
    public void An_unexpected_failure_becomes_a_verification_problem_instead_of_vanishing()
    {
        var v = new MigrationSession.VerifyResult();

        MigrationSession.NoteVerifyQueryFailure(new TimeoutException("실행 시간 제한 초과"), "FK 검사 STD_A.REF_B → STD_B", v);

        Assert.False(v.Ok);
        var problem = Assert.Single(v.Problems);
        Assert.Contains("FK 검사 STD_A.REF_B → STD_B", problem);   // 어느 검사인지
        Assert.Contains("확인하지 못함", problem);                  // 「통과」가 아니라 「확인 못함」
        Assert.Contains("실행 시간 제한 초과", problem);             // 원인
        Assert.StartsWith("✗ ", Assert.Single(v.Lines));
    }

    [Fact]
    public void Several_failures_are_all_listed()
    {
        var v = new MigrationSession.VerifyResult();
        MigrationSession.NoteVerifyQueryFailure(new InvalidOperationException("a"), "검사1", v);
        MigrationSession.NoteVerifyQueryFailure(new InvalidOperationException("b"), "검사2", v);

        Assert.Equal(2, v.Problems.Count);
        Assert.Equal(2, v.Lines.Count);
    }

    [Fact]
    public void A_clean_result_stays_ok_until_something_is_noted()
    {
        var v = new MigrationSession.VerifyResult();
        Assert.True(v.Ok);
    }
}
