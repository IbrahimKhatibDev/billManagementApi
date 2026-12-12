namespace BillsMinimalApi.Photos;

/// <summary>
/// The <c>PhotoStorage</c> configuration section. Access keys are not here on
/// purpose: they come from <c>R2_ACCESS_KEY_ID</c> and <c>R2_SECRET_ACCESS_KEY</c>
/// environment variables and nowhere else, so they cannot end up in a committed
/// settings file.
/// </summary>
public sealed class PhotoStorageOptions
{
    public const string SectionName = "PhotoStorage";

    public const string AccessKeyVariable = "R2_ACCESS_KEY_ID";

    public const string SecretKeyVariable = "R2_SECRET_ACCESS_KEY";

    public string Provider { get; set; } = "Local";

    public string LocalPath { get; set; } = "data/receipt-photos";

    public string Endpoint { get; set; } = "";

    public string Bucket { get; set; } = "";

    public string Region { get; set; } = "auto";

    public bool ForcePathStyle { get; set; } = true;
}
