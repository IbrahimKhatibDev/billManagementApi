namespace BillsMinimalApi.Queries;

/// <summary>
/// Turns typed search text into a literal LIKE/ILIKE pattern. Shared by the
/// bill and expense searches, which both have to treat "50%" as three
/// characters rather than as "anything starting with 50".
/// </summary>
internal static class LikePattern
{
    /// <summary>A single backslash. Pass it to the three-argument
    /// <c>EF.Functions.ILike</c>: the two-argument form emits <c>ESCAPE ''</c>
    /// and the escapes below would then match as literal backslashes.</summary>
    public const string EscapeCharacter = "\\";

    /// <summary>Backslashes are doubled first, or they would escape the
    /// escapes added after them.</summary>
    public static string Escape(string value) => value
        .Replace("\\", "\\\\")
        .Replace("%", "\\%")
        .Replace("_", "\\_");

    /// <summary>"Contains <paramref name="search"/>", escaped.</summary>
    public static string Contains(string search) => $"%{Escape(search.Trim())}%";
}
