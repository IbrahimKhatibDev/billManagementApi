namespace BillsMinimalApi.Receipts;

/// <summary>
/// The <c>Receipts</c> configuration section. API keys are not here on
/// purpose: they come from the <c>GEMINI_API_KEY</c> or
/// <c>ANTHROPIC_API_KEY</c> environment variable and from nowhere else, so
/// they cannot end up in a committed settings file.
/// </summary>
public sealed class ReceiptOptions
{
    public const string SectionName = "Receipts";

    public const string GeminiApiKeyVariable = "GEMINI_API_KEY";

    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";

    /// <summary>Which provider reads receipts: <c>Gemini</c> (default) or <c>Claude</c>.</summary>
    public string Provider { get; set; } = "Gemini";

    /// <summary>Tier 1 Gemini model. Changing it is a configuration change:
    /// <c>Receipts__GeminiModel</c> in the environment.</summary>
    public string GeminiModel { get; set; } = "gemini-2.5-flash-lite";

    /// <summary>Tier 2 Gemini fallback model when Tier 1 returns an incomplete
    /// or failed read. Blank or equal to <see cref="GeminiModel"/> disables
    /// escalation. <c>Receipts__GeminiFallbackModel</c> in the environment.</summary>
    public string GeminiFallbackModel { get; set; } = "gemini-2.5-flash";

    /// <summary>Claude model used when <see cref="Provider"/> is <c>Claude</c>.
    /// Changing it is a configuration change: <c>Receipts__Model</c> in the
    /// environment.</summary>
    public string Model { get; set; } = "claude-sonnet-5-5";
}
