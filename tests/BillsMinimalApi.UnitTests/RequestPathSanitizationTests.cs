using BillsMinimalApi.Logging;

namespace BillsMinimalApi.UnitTests;

public sealed class RequestPathSanitizationTests
{
    [Theory]
    [InlineData("/restapi/invites/secret-token-123", "/restapi/invites/{token}")]
    [InlineData("/restapi/invites/secret-token-123/join", "/restapi/invites/{token}/join")]
    [InlineData("/RESTAPI/INVITES/Secret_Token-9/join", "/restapi/invites/{token}/join")]
    [InlineData("/restapi/invites/secret-token-123/", "/restapi/invites/{token}/")]
    [InlineData("/restapi/invites/secret-token-123?foo=bar", "/restapi/invites/{token}?foo=bar")]
    [InlineData("/restapi/invites/", "/restapi/invites/")]
    [InlineData("/restapi/invites/?foo=bar", "/restapi/invites/?foo=bar")]
    [InlineData("/restapi/invites//join", "/restapi/invites//join")]
    [InlineData("/restapi/invites", "/restapi/invites")]
    [InlineData("/restapi/spaces/42/invites", "/restapi/spaces/42/invites")]
    [InlineData("/restapi/spaces/42/invites/7", "/restapi/spaces/42/invites/7")]
    [InlineData("/restapi/BillDtos", "/restapi/BillDtos")]
    [InlineData("", "")]
    public void SanitizeRequestPath_redacts_only_invite_token_segment(string input, string expected)
    {
        Assert.Equal(expected, LoggingSetup.SanitizeRequestPath(input));
    }
}
