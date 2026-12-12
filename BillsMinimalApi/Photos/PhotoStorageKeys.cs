namespace BillsMinimalApi.Photos;

public static class PhotoStorageKeys
{
    private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();

    public static string NewKey() => $"receipt-photos/{Guid.NewGuid():N}";

    public static string Validate(string storageKey)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
        {
            throw new ArgumentException("Storage key must not be blank.", nameof(storageKey));
        }

        if (storageKey.StartsWith('/') || storageKey.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("Storage key must be a relative forward-slash path.", nameof(storageKey));
        }

        foreach (var ch in storageKey)
        {
            if (char.IsControl(ch) || Array.IndexOf(InvalidPathChars, ch) >= 0)
            {
                throw new ArgumentException("Storage key contains invalid characters.", nameof(storageKey));
            }
        }

        foreach (var segment in storageKey.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw new ArgumentException("Storage key contains invalid path segments.", nameof(storageKey));
            }
        }

        return storageKey;
    }
}
