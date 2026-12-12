using System.Text;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// Builds Gemini REST <c>generateContent</c> payloads with thinking disabled and
/// a JSON Schema output constraint, and parses Gemini response envelopes into
/// <see cref="ReceiptReaderResult"/> without throwing on unexpected shapes.
/// </summary>
public static class GeminiReceiptRequest
{
    /// <summary>Room for 200 line items without truncating JSON.</summary>
    public const int MaxOutputTokens = 8192;

    private const string UserPrompt = "Read this receipt.";

    private static readonly HashSet<string> BlockedFinishReasons = new(StringComparer.Ordinal)
    {
        "SAFETY",
        "RECITATION",
        "PROHIBITED_CONTENT",
        "BLOCKLIST",
        "SPII",
        "IMAGE_SAFETY",
    };

    private static readonly object SystemInstruction = new
    {
        parts = new[] { new { text = ReceiptRequest.Instructions } },
    };

    private static readonly JsonElement ResponseSchema = BuildSchema();

    public static string EndpointPath(string model) =>
        $"v1beta/models/{Uri.EscapeDataString(model)}:generateContent";

    public static string BuildJson(IReadOnlyList<ReceiptImage> images)
    {
        var parts = new List<object>(images.Count + 1);

        foreach (var image in images)
        {
            parts.Add(new
            {
                inlineData = new
                {
                    mimeType = ImageUploadRules.NormalizeType(image.ContentType) ?? "image/jpeg",
                    data = Convert.ToBase64String(image.Bytes),
                },
            });
        }

        parts.Add(new { text = UserPrompt });

        var payload = new
        {
            systemInstruction = SystemInstruction,
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts,
                },
            },
            generationConfig = new
            {
                thinkingConfig = new { thinkingBudget = 0 },
                responseMimeType = "application/json",
                maxOutputTokens = MaxOutputTokens,
                responseJsonSchema = ResponseSchema,
            },
        };

        return JsonSerializer.Serialize(payload);
    }

    public static ReceiptReaderResult ParseResponse(string? responseJson, string requestedModel)
    {
        if (string.IsNullOrWhiteSpace(responseJson))
        {
            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, requestedModel);
        }

        JsonDocument doc;

        try
        {
            doc = JsonDocument.Parse(responseJson);
        }
        catch (JsonException)
        {
            return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, requestedModel);
        }

        using (doc)
        {
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, requestedModel);
            }

            var model = ReadNonEmptyString(root, "modelVersion") ?? requestedModel;
            var (inputTokens, outputTokens, cachedInputTokens) = ReadUsage(root);

            if (IsPromptBlocked(root))
            {
                return ReceiptReaderResult.Failed(
                    ClaudeReceiptReader.DeclinedMessage, model, inputTokens, outputTokens, cachedInputTokens);
            }

            if (!TryGetFirstCandidate(root, out var candidate))
            {
                return ReceiptReaderResult.Failed(
                    ReceiptReadings.CouldNotRead, model, inputTokens, outputTokens, cachedInputTokens);
            }

            if (ReadNonEmptyString(candidate, "finishReason") is { } finishReason
                && BlockedFinishReasons.Contains(finishReason))
            {
                return ReceiptReaderResult.Failed(
                    ClaudeReceiptReader.DeclinedMessage, model, inputTokens, outputTokens, cachedInputTokens);
            }

            var text = ExtractCandidateText(candidate);

            return ReceiptRequest.Parse(text) is { } reading
                ? ReceiptReaderResult.Read(reading, model, inputTokens, outputTokens, cachedInputTokens)
                : ReceiptReaderResult.Failed(
                    ReceiptReadings.CouldNotRead, model, inputTokens, outputTokens, cachedInputTokens);
        }
    }

    private static string? ReadNonEmptyString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop)
        && prop.ValueKind == JsonValueKind.String
        && prop.GetString() is { } value
        && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    private static (long? Input, long? Output, long? Cached) ReadUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usageMetadata", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return (null, null, null);
        }

        return (
            ReadInt64(usage, "promptTokenCount"),
            ReadInt64(usage, "candidatesTokenCount"),
            ReadInt64(usage, "cachedContentTokenCount"));
    }

    private static long? ReadInt64(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop)
        && prop.ValueKind == JsonValueKind.Number
        && prop.TryGetInt64(out var value)
            ? value
            : null;

    private static bool IsPromptBlocked(JsonElement root) =>
        root.TryGetProperty("promptFeedback", out var feedback)
        && feedback.ValueKind == JsonValueKind.Object
        && ReadNonEmptyString(feedback, "blockReason") is not null;

    private static bool TryGetFirstCandidate(JsonElement root, out JsonElement candidate)
    {
        if (root.TryGetProperty("candidates", out var candidates) && candidates.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in candidates.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object)
                {
                    candidate = item;
                    return true;
                }

                break;
            }
        }

        candidate = default;
        return false;
    }

    private static string? ExtractCandidateText(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        StringBuilder? builder = null;
        string? single = null;

        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (!part.TryGetProperty("text", out var textProp) || textProp.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = textProp.GetString();

            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (single is null)
            {
                single = text;
            }
            else
            {
                builder ??= new StringBuilder(single);
                builder.Append(text);
            }
        }

        return builder is not null ? builder.ToString() : single;
    }

    private static JsonElement BuildSchema()
    {
        static object Nullable(string type) => new { type = new[] { type, "null" } };

        var schema = new
        {
            type = "object",
            properties = new
            {
                merchant = Nullable("string"),
                date = Nullable("string"),
                dateOrderClear = new { type = "boolean" },
                total = Nullable("number"),
                category = new
                {
                    type = "string",
                    @enum = SpendingCategories.All.Select(category => category.ToString()).ToArray(),
                },
                items = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            name = new { type = "string" },
                            amount = Nullable("number"),
                        },
                        required = new[] { "name", "amount" },
                        additionalProperties = false,
                    },
                },
                note = Nullable("string"),
            },
            required = new[] { "merchant", "date", "dateOrderClear", "total", "category", "items", "note" },
            additionalProperties = false,
        };

        return JsonSerializer.SerializeToElement(schema);
    }
}
