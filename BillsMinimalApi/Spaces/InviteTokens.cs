using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace BillsMinimalApi.Spaces;

/// <summary>
/// Generates single-use space invite tokens and derives the SHA-256 hex digest
/// stored at rest. Raw tokens are returned once at creation and never persisted
/// or logged.
/// </summary>
public static class InviteTokens
{
    public const int TokenByteLength = 32;

    public static (string RawToken, string TokenHash) Generate()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenByteLength);
        var rawToken = Base64Url.EncodeToString(bytes);
        return (rawToken, Hash(rawToken));
    }

    public static string Hash(string rawToken)
    {
        ArgumentNullException.ThrowIfNull(rawToken);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexStringLower(digest);
    }
}
