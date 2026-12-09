namespace BillsMinimalApi.Receipts;

/// <summary>
/// What an uploaded receipt photo has to be. One place, because two routes take
/// photos — the one that reads them and the one that stores them — and a file
/// the first accepted must never be one the second refuses.
/// </summary>
public static class ImageUploadRules
{
    /// <summary>The multipart field both routes read. Files under any other
    /// name are not photos and are not counted.</summary>
    public const string FieldName = "photos";

    /// <summary>In one request, and on one expense.</summary>
    public const int MaxPhotos = 4;

    public const long MaxBytes = 5 * 1024 * 1024;

    public const string NoPhotosMessage = "Send at least one photo, in the form field named photos.";

    public const string TooManyMessage = "At most 4 photos at a time.";

    public const string WrongTypeMessage = "Photos must be JPEG, PNG or WebP images.";

    public const string EmptyMessage = "One of the photos is empty.";

    public const string TooBigMessage = "Each photo can be at most 5 MB.";

    public const string ExpenseFullMessage = "An expense can have at most 4 photos.";

    private static readonly string[] AllowedTypes = { "image/jpeg", "image/png", "image/webp" };

    /// <summary>
    /// The sentence for the first rule these files break, or null when they
    /// are all acceptable. Takes the declared type and the length rather than
    /// the form files themselves so the rules can be tested without a request.
    /// </summary>
    public static string? Check(IReadOnlyList<(string? ContentType, long Length)> files)
    {
        if (files.Count == 0)
        {
            return NoPhotosMessage;
        }

        if (files.Count > MaxPhotos)
        {
            return TooManyMessage;
        }

        foreach (var (contentType, length) in files)
        {
            if (NormalizeType(contentType) is null)
            {
                return WrongTypeMessage;
            }

            if (length == 0)
            {
                return EmptyMessage;
            }

            if (length > MaxBytes)
            {
                return TooBigMessage;
            }
        }

        return null;
    }

    public static string? Check(IReadOnlyList<IFormFile> files) =>
        Check(files.Select(f => ((string?)f.ContentType, f.Length)).ToList());

    /// <summary>
    /// The content type as it is stored and sent on: lower case, with any
    /// parameters dropped ("image/jpeg; charset=binary" is still a JPEG). Null
    /// when it is not one of the three types allowed.
    /// </summary>
    public static string? NormalizeType(string? contentType)
    {
        var type = contentType?.Split(';')[0].Trim().ToLowerInvariant();

        return type is not null && AllowedTypes.Contains(type) ? type : null;
    }

    public static async Task<byte[]> ReadAsync(IFormFile file, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream(capacity: (int)file.Length);
        await file.CopyToAsync(buffer, cancellationToken);
        return buffer.ToArray();
    }
}
