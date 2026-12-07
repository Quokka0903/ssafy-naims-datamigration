using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// ';' 가 든 비밀번호는 지원하지 않기로 했다(접속문자열이 ';' 에서 끊긴다). 입력 단계에서 거부하는 규칙.
/// 현재 운영 비밀번호(naims2!, Naims12#2026 …)는 모두 통과해야 한다 — 이 규칙이 평소 흐름을 막으면 안 된다.
/// </summary>
public sealed class PasswordInputTests
{
    [Theory]
    [InlineData("naims2!")]
    [InlineData("Naims12#2026")]
    [InlineData("a=b&c")]          // '=' · '&' 는 문제없다(값 시작 이후의 '=' 는 키가 아니다)
    [InlineData("\"quoted\"")]
    [InlineData("{brace}")]
    [InlineData("")]
    [InlineData(null)]
    public void Ordinary_passwords_are_accepted(string? pwd)
        => Assert.Null(SecretStore.PasswordProblem(pwd));

    [Theory]
    [InlineData("a;b")]
        [InlineData("trailing;")]
    [InlineData("\"a;b\"")]       // 따옴표로 감싸도 저장·복원 경로가 따옴표를 풀지 않으므로 거부
    public void A_semicolon_is_rejected_with_an_explanation(string pwd)
    {
        var why = SecretStore.PasswordProblem(pwd);
        Assert.NotNull(why);
        Assert.Contains(";", why);
        if (pwd.Length > 1) Assert.DoesNotContain(pwd, why);   // 안내 문구에 비밀번호 자체를 싣지 않는다
    }

    [Fact]
    public void A_lone_semicolon_is_rejected() => Assert.NotNull(SecretStore.PasswordProblem(";"));

    [Theory]
    [InlineData("naims2!")]
    [InlineData("Naims12#2026")]
    [InlineData("a=b&c")]
    public void Accepted_passwords_survive_the_store_and_restore_round_trip(string pwd)
    {
        var conn = SecretStore.WithPassword("Server=h;User Id=u;", pwd);
        Assert.Equal(pwd, SecretStore.PasswordOf(conn));
    }
}
