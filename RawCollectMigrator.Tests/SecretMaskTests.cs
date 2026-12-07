using RawCollectMigrator.Features.DbToDb.Services;
using RawCollectMigrator.Infrastructure;
using Xunit;

namespace RawCollectMigrator.Tests;

/// <summary>
/// 접속문자열에서 비밀번호를 가리는 규칙(SecretStore.Mask · MaskInText · StripPassword · WithPassword).
/// 예전에는 같은 정규식이 7곳에 복사돼 있었고 값을 `[^;]*` 로 잡아, 비밀번호가 따옴표·중괄호로 감싸여 안에 ';' 가 있으면
/// 첫 ';' 뒤쪽이 보고서·로그·크래시 로그·(StripPassword 는) 디스크 설정에 그대로 남았다.
/// 값에는 SECRET 이라는 표지를 심어, 어떤 경우에도 출력에 남으면 안 된다는 것을 직접 확인한다.
/// </summary>
public sealed class SecretMaskTests
{
    // ── Mask: 종전 동작 보존 ─────────────────────────────────────────

    [Theory]
    [InlineData("Driver={Oracle in OraDB12Home1};Dbq=h:1522/N;Uid=U;Pwd=naims2!;", "Driver={Oracle in OraDB12Home1};Dbq=h:1522/N;Uid=U;Pwd=***;")]
    [InlineData("Server=s;User Id=sa;Password=S3cret;Encrypt=false", "Server=s;User Id=sa;Password=***;Encrypt=false")]
    [InlineData("A=b;Pwd=zzz", "A=b;Pwd=***")]                       // 맨 끝(세미콜론 없음)
    [InlineData("PASSWORD=x;a=1", "PASSWORD=***;a=1")]                // 키 표기(대소문자)는 보존
    [InlineData("Server=s;Trusted_Connection=yes;", "Server=s;Trusted_Connection=yes;")]   // 비밀번호 없으면 그대로
    [InlineData("Server=s;Uid=sa;", "Server=s;Uid=sa;")]              // 계정은 비밀이 아니다
    public void Mask_hides_plain_values_and_keeps_the_rest_of_the_string(string input, string expected)
        => Assert.Equal(expected, SecretStore.Mask(input));

    [Fact]
    public void Mask_of_null_or_empty_is_empty() { Assert.Equal("", SecretStore.Mask("")); Assert.Equal("", SecretStore.Mask(null!)); }

    // ── Mask: 이번에 고친 것 — 감싼 값 속의 ';' ───────────────────────

    [Theory]
    [InlineData("Server=h;Password=\"a;SECRET\";User=u", "Server=h;Password=***;User=u")]
    [InlineData("DSN=n;PWD={ab;SECRET};UID=u", "DSN=n;PWD=***;UID=u")]
    [InlineData("Server=h;Password='p;SECRET';x=1", "Server=h;Password=***;x=1")]
    [InlineData("Server=h;Password=\"onlyquoted\"", "Server=h;Password=***")]
    public void Mask_treats_a_quoted_or_braced_value_as_one_piece_even_when_it_contains_semicolons(string input, string expected)
        => Assert.Equal(expected, SecretStore.Mask(input));

    [Theory]
    [InlineData("Password=\"x;SECRET;y\"")]
    [InlineData("Pwd={x;SECRET;y}")]
    [InlineData("password='x;SECRET;y'")]
    [InlineData("Pwd=SECRET")]
    [InlineData("Server=a;Pwd={ SECRET with spaces };Uid=u;Password=\"SECRET;again\";")]
    public void Mask_never_leaves_the_secret_in_the_output(string input)
        => Assert.DoesNotContain("SECRET", SecretStore.Mask(input));

    [Fact]
    public void Mask_is_idempotent()
    {
        var once = SecretStore.Mask("Server=h;Password=\"a;SECRET\";Pwd={b;SECRET}");
        Assert.Equal(once, SecretStore.Mask(once));
    }

    [Fact]
    public void An_unterminated_quote_falls_back_to_the_old_behaviour_instead_of_hiding_the_rest_of_the_string()
        => Assert.Equal("Server=h;Password=***;x=1", SecretStore.Mask("Server=h;Password=\"abc;x=1"));

    [Fact]
    public void Report_and_log_masking_goes_through_the_same_rule()
    {
        const string Conn = "Server=h;Password=\"a;SECRET\";Pwd={b;SECRET};Uid=u";
        Assert.Equal(SecretStore.Mask(Conn), MigrationReportWriter.MaskConn(Conn));
        Assert.DoesNotContain("SECRET", MigrationReportWriter.MaskConn(Conn));
    }

    // ── MaskInText: 문장 속에 섞인 접속문자열(예외 메시지·크래시 로그) ──

    [Theory]
    [InlineData("연결 실패: Pwd=naims2! 로 접속", "연결 실패: Pwd=**** 로 접속")]           // 값은 공백에서 멈춘다 — 문장은 남긴다
    [InlineData("Server=x;Pwd=p1;Uid=u", "Server=x;Pwd=****;Uid=u")]
    [InlineData("실패 Password=\"a b;SECRET\" 이므로", "실패 Password=**** 이므로")]       // 따옴표 값은 통째로(예전엔 값 전체가 샜다)
    [InlineData("값 Pwd={a;SECRET} 끝", "값 Pwd=**** 끝")]
    [InlineData("비밀번호 얘기가 없는 평범한 오류 문장", "비밀번호 얘기가 없는 평범한 오류 문장")]
    public void MaskInText_hides_the_value_and_keeps_the_sentence(string input, string expected)
        => Assert.Equal(expected, SecretStore.MaskInText(input));

    // ── 디스크에 남는 경로: StripPassword · WithPassword ─────────────

    [Theory]
    [InlineData("Server=h;Password=abc;User=u", "Server=h;Password=;User=u")]
    [InlineData("Server=h;Password=\"a;SECRET\";User=u", "Server=h;Password=;User=u")]
    [InlineData("DSN=n;Pwd={a;SECRET};Uid=u", "DSN=n;Pwd=;Uid=u")]
    public void StripPassword_removes_the_whole_value_so_no_part_of_it_is_saved_to_disk(string input, string expected)
    {
        var stripped = SecretStore.StripPassword(input);

        Assert.Equal(expected, stripped);
        Assert.DoesNotContain("SECRET", stripped);
    }

    [Fact]
    public void WithPassword_replaces_a_quoted_value_completely_instead_of_corrupting_the_string()
        => Assert.Equal("Server=h;Password=NEW;User=u",
                        SecretStore.WithPassword("Server=h;Password=\"a;OLD\";User=u", "NEW"));
}
