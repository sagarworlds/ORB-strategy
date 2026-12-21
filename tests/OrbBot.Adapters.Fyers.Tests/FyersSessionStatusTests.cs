using System.Net;
using OrbBot.Core.Ports;

namespace OrbBot.Adapters.Fyers.Tests;

/// <summary>Spec section 10, test 33: session status maps correctly (Ready, NeedsLogin, Error).</summary>
public sealed class FyersSessionStatusTests
{
    private static readonly Uri LoginUrl = new("https://example.invalid/login");

    [Fact]
    public void Test33_a_good_profile_response_is_ready()
    {
        Assert.IsType<SessionReady>(FyersSessionStatus.FromResponse(HttpStatusCode.OK, Fixtures.ProfileOk, LoginUrl));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, Fixtures.BadToken)]
    [InlineData(HttpStatusCode.OK, Fixtures.ExpiredToken)]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.Forbidden, "{}")]
    public void Test33_a_missing_or_expired_token_needs_login_and_carries_the_login_link(HttpStatusCode status, string body)
    {
        SessionNeedsLogin needsLogin = Assert.IsType<SessionNeedsLogin>(FyersSessionStatus.FromResponse(status, body, LoginUrl));

        Assert.Equal(LoginUrl, needsLogin.LoginUrl);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"s":"error","code":-999,"message":"boom"}""", "boom")]
    [InlineData(HttpStatusCode.InternalServerError, "<html>oops</html>", "not JSON")]
    [InlineData(HttpStatusCode.OK, """{"s":"ok"}""" , null)]
    public void Test33_anything_else_is_an_error_with_a_message(HttpStatusCode status, string body, string? expectedFragment)
    {
        SessionStatus result = FyersSessionStatus.FromResponse(status, body, LoginUrl);

        if (expectedFragment is null)
        {
            Assert.IsType<SessionReady>(result);
            return;
        }

        Assert.Contains(expectedFragment, Assert.IsType<SessionError>(result).Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Test33_a_server_error_with_an_ok_body_is_not_ready()
    {
        Assert.IsType<SessionError>(FyersSessionStatus.FromResponse(HttpStatusCode.BadGateway, Fixtures.ProfileOk, LoginUrl));
    }
}
