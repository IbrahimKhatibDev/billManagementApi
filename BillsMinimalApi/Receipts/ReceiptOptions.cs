namespace BillsMinimalApi.Receipts;

/// <summary>
/// The <c>Receipts</c> configuration section. The API key is not here on
/// purpose: it comes from the <c>ANTHROPIC_API_KEY</c> environment variable and
/// from nowhere else, so it cannot end up in a committed settings file.
/// </summary>
public sealed class ReceiptOptions
{
    public const string SectionName = "Receipts";

    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";

    /// <summary>Which model reads. Changing it is a configuration change:
    /// <c>Receipts__Model</c> in the environment.</summary>
    public string Model { get; set; } = "claude-sonnet-5-5";
}
