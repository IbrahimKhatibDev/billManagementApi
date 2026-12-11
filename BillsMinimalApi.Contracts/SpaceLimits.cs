namespace BillsMinimalApi.Contracts;

/// <summary>HTTP header carrying the active space ID across API requests.</summary>
public static class SpaceHeaders
{
    public const string HeaderName = "X-Space-Id";
}

/// <summary>Shared validation and invite bounds for spaces and member display names.</summary>
public static class SpaceLimits
{
    public const int MaxNameLength = 60;

    public const int MaxDisplayNameLength = 60;

    public const int MaxActiveInvites = 20;

    public const int InviteLifetimeDays = 7;

    public const int MaxSettlementNoteLength = 140;
}

/// <summary>Derives and normalizes member display names without external dependencies.</summary>
public static class DisplayNames
{
    private const string Fallback = "User";

    /// <summary>Takes the trimmed local part before <c>@</c>, clamped to
    /// <see cref="SpaceLimits.MaxDisplayNameLength"/>, or <c>"User"</c> when blank.</summary>
    public static string FromEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return Fallback;
        }

        var trimmed = email.Trim();
        var at = trimmed.IndexOf('@');
        var local = (at >= 0 ? trimmed[..at] : trimmed).Trim();
        if (string.IsNullOrEmpty(local))
        {
            return Fallback;
        }

        return local.Length <= SpaceLimits.MaxDisplayNameLength
            ? local
            : local[..SpaceLimits.MaxDisplayNameLength].TrimEnd();
    }

    /// <summary>Returns the trimmed display name when non-empty, otherwise
    /// <see cref="FromEmail"/> on <paramref name="fallbackEmail"/>.</summary>
    public static string Normalize(string? displayName, string? fallbackEmail)
    {
        var trimmed = displayName?.Trim();
        return string.IsNullOrEmpty(trimmed) ? FromEmail(fallbackEmail) : trimmed;
    }
}
