using System.Security.Cryptography;
using System.Text;
using BillsMinimalApi.Spaces;

namespace BillsMinimalApi.UnitTests;

public sealed class InviteTokensTests
{
    [Fact]
    public void Generate_produces_url_safe_token_and_matching_64_char_lowercase_sha256_hash()
    {
        var (rawToken, tokenHash) = InviteTokens.Generate();

        // 32 random bytes encoded as unpadded base64url is always 43 characters.
        Assert.Equal(43, rawToken.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", rawToken);
        Assert.DoesNotContain('+', rawToken);
        Assert.DoesNotContain('/', rawToken);
        Assert.DoesNotContain('=', rawToken);

        Assert.Equal(64, tokenHash.Length);
        Assert.Matches("^[0-9a-f]{64}$", tokenHash);

        var expectedHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));
        Assert.Equal(expectedHash, tokenHash);
        Assert.Equal(tokenHash, InviteTokens.Hash(rawToken));
    }

    [Fact]
    public void Two_generated_tokens_differ()
    {
        var first = InviteTokens.Generate();
        var second = InviteTokens.Generate();

        Assert.NotEqual(first.RawToken, second.RawToken);
        Assert.NotEqual(first.TokenHash, second.TokenHash);
    }
}
