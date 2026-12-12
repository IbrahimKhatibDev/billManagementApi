using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.UnitTests;

public sealed class GeminiReceiptRequestTests
{
    private static readonly ReceiptImage First = new("image/jpeg", new byte[] { 1, 2, 3 });

    private static readonly ReceiptImage Second = new("image/png", new byte[] { 4, 5, 6 });

    private static readonly ReceiptImage Third = new("image/webp", new byte[] { 7, 8, 9 });

    [Fact]
    public void EndpointPath_escapes_model_name()
    {
        Assert.Equal(
            "v1beta/models/gemini-2.5-flash:generateContent",
            GeminiReceiptRequest.EndpointPath("gemini-2.5-flash"));

        Assert.Equal(
            "v1beta/models/gemini%2F2.5%20flash:generateContent",
            GeminiReceiptRequest.EndpointPath("gemini/2.5 flash"));
    }

    [Fact]
    public void BuildJson_puts_instructions_in_systemInstruction_images_in_order_thinking_off_and_json_schema()
    {
        var payloadJson = GeminiReceiptRequest.BuildJson(new[] { First, Second, Third });

        Assert.DoesNotContain("Today's date", payloadJson);

        using var doc = JsonDocument.Parse(payloadJson);
        var root = doc.RootElement;

        var systemParts = root.GetProperty("systemInstruction").GetProperty("parts").EnumerateArray().ToList();
        var systemText = Assert.Single(systemParts).GetProperty("text").GetString();
        Assert.Equal(ReceiptRequest.Instructions, systemText);

        var contents = root.GetProperty("contents").EnumerateArray().ToList();
        var userMessage = Assert.Single(contents);
        Assert.Equal("user", userMessage.GetProperty("role").GetString());

        var parts = userMessage.GetProperty("parts").EnumerateArray().ToList();
        Assert.Equal(4, parts.Count);

        var expectedImages = new[] { First, Second, Third };
        for (var i = 0; i < expectedImages.Length; i++)
        {
            var inlineData = parts[i].GetProperty("inlineData");
            Assert.Equal(expectedImages[i].ContentType, inlineData.GetProperty("mimeType").GetString());
            Assert.Equal(Convert.ToBase64String(expectedImages[i].Bytes), inlineData.GetProperty("data").GetString());
        }

        Assert.Equal("Read this receipt.", parts[3].GetProperty("text").GetString());

        var generationConfig = root.GetProperty("generationConfig");
        Assert.Equal(0, generationConfig.GetProperty("thinkingConfig").GetProperty("thinkingBudget").GetInt32());
        Assert.Equal("application/json", generationConfig.GetProperty("responseMimeType").GetString());
        Assert.Equal(8192, GeminiReceiptRequest.MaxOutputTokens);
        Assert.Equal(GeminiReceiptRequest.MaxOutputTokens, generationConfig.GetProperty("maxOutputTokens").GetInt32());

        var schema = generationConfig.GetProperty("responseJsonSchema");
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());

        var required = schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).ToList();
        Assert.Equal(
            new[] { "category", "date", "dateOrderClear", "items", "merchant", "note", "total" },
            required.Order());

        var props = schema.GetProperty("properties");
        Assert.Equal(
            required.Order(),
            props.EnumerateObject().Select(p => p.Name).Order());

        AssertNullableType(props.GetProperty("merchant"), "string");
        AssertNullableType(props.GetProperty("date"), "string");
        Assert.Equal("boolean", props.GetProperty("dateOrderClear").GetProperty("type").GetString());
        AssertNullableType(props.GetProperty("total"), "number");
        AssertNullableType(props.GetProperty("note"), "string");

        var category = props.GetProperty("category");
        Assert.Equal("string", category.GetProperty("type").GetString());
        var categoryEnum = category.GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(13, categoryEnum.Count);
        Assert.Equal(
            SpendingCategories.All.Select(c => c.ToString()),
            categoryEnum);

        var items = props.GetProperty("items");
        Assert.Equal("array", items.GetProperty("type").GetString());
        var itemObj = items.GetProperty("items");
        Assert.Equal("object", itemObj.GetProperty("type").GetString());
        Assert.False(itemObj.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(
            new[] { "amount", "name" },
            itemObj.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).Order());

        var itemProps = itemObj.GetProperty("properties");
        Assert.Equal("string", itemProps.GetProperty("name").GetProperty("type").GetString());
        AssertNullableType(itemProps.GetProperty("amount"), "number");
    }

    [Fact]
    public void ParseResponse_extracts_reading_modelVersion_and_token_usage_including_cached_tokens()
    {
        var innerReading = """
            {
              "merchant": "Corner Grocery",
              "date": "2026-12-03",
              "dateOrderClear": false,
              "total": 47.49,
              "category": "Groceries",
              "items": [
                { "name": "Bananas", "amount": 1.2 },
                { "name": "Smudged", "amount": null }
              ],
              "note": null
            }
            """;

        var responseJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        role = "model",
                        parts = new object[]
                        {
                            new { thought = true, text = """{"merchant":"Thinking Noise","date":null,"dateOrderClear":true,"total":999.99,"category":"Other","items":[],"note":null}""" },
                            new { text = innerReading },
                        },
                    },
                    finishReason = "STOP",
                },
            },
            usageMetadata = new
            {
                promptTokenCount = 1500,
                candidatesTokenCount = 120,
                cachedContentTokenCount = 900,
            },
            modelVersion = "gemini-2.5-flash-001",
        });

        var result = GeminiReceiptRequest.ParseResponse(responseJson, "gemini-2.5-flash");

        Assert.Null(result.FailureReason);
        Assert.NotNull(result.Reading);
        Assert.Equal("Corner Grocery", result.Reading.Merchant);
        Assert.Equal("2026-12-03", result.Reading.Date);
        Assert.False(result.Reading.DateOrderClear);
        Assert.Equal(47.49m, result.Reading.Total);
        Assert.Equal("Groceries", result.Reading.Category);
        Assert.Equal(2, result.Reading.Items!.Count);
        Assert.Equal("gemini-2.5-flash-001", result.Model);
        Assert.Equal(1500, result.InputTokens);
        Assert.Equal(120, result.OutputTokens);
        Assert.Equal(900, result.CachedInputTokens);
        Assert.False(result.Escalated);
    }

    [Fact]
    public void ParseResponse_falls_back_to_requestedModel_and_handles_missing_usage_fields()
    {
        var innerReading = """{"merchant":"Cafe","date":null,"dateOrderClear":true,"total":5.5,"category":"Dining","items":[],"note":null}""";

        var responseJson = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text = innerReading } },
                    },
                },
            },
            modelVersion = "   ",
            usageMetadata = new
            {
                promptTokenCount = 400,
            },
        });

        var result = GeminiReceiptRequest.ParseResponse(responseJson, "gemini-2.5-flash");

        Assert.Null(result.FailureReason);
        Assert.NotNull(result.Reading);
        Assert.Equal("Cafe", result.Reading.Merchant);
        Assert.Equal("gemini-2.5-flash", result.Model);
        Assert.Equal(400, result.InputTokens);
        Assert.Null(result.OutputTokens);
        Assert.Null(result.CachedInputTokens);
    }

    [Fact]
    public void Safety_and_prompt_block_responses_return_declined_and_malformed_json_never_throws()
    {
        var promptBlocked = """
            {
              "promptFeedback": {
                "blockReason": "SAFETY"
              },
              "usageMetadata": {
                "promptTokenCount": 320
              }
            }
            """;

        var promptBlockedResult = GeminiReceiptRequest.ParseResponse(promptBlocked, "gemini-2.5-flash");
        Assert.Null(promptBlockedResult.Reading);
        Assert.Equal(ClaudeReceiptReader.DeclinedMessage, promptBlockedResult.FailureReason);
        Assert.Equal("gemini-2.5-flash", promptBlockedResult.Model);
        Assert.Equal(320, promptBlockedResult.InputTokens);
        Assert.Null(promptBlockedResult.OutputTokens);

        foreach (var finishReason in new[] { "SAFETY", "RECITATION", "PROHIBITED_CONTENT", "BLOCKLIST", "SPII", "IMAGE_SAFETY" })
        {
            var blockedCandidate = JsonSerializer.Serialize(new
            {
                candidates = new[]
                {
                    new
                    {
                        finishReason,
                    },
                },
                modelVersion = "gemini-2.5-pro",
                usageMetadata = new
                {
                    promptTokenCount = 500,
                    candidatesTokenCount = 0,
                },
            });

            var result = GeminiReceiptRequest.ParseResponse(blockedCandidate, "gemini-2.5-flash");
            Assert.Null(result.Reading);
            Assert.Equal(ClaudeReceiptReader.DeclinedMessage, result.FailureReason);
            Assert.Equal("gemini-2.5-pro", result.Model);
            Assert.Equal(500, result.InputTokens);
            Assert.Equal(0, result.OutputTokens);
        }

        var truncatedCandidate = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text = """{ "merchant": "Cut off""" } },
                    },
                    finishReason = "MAX_TOKENS",
                },
            },
            usageMetadata = new
            {
                promptTokenCount = 800,
                candidatesTokenCount = 8192,
            },
        });

        foreach (var badResponse in new[]
        {
            null,
            "",
            "   ",
            "not json at all",
            "[]",
            "{}",
            """{"candidates": "not-an-array"}""",
            """{"candidates": []}""",
            """{"candidates": [{}]}""",
            """{"candidates": [{"content": {"parts": []}}]}""",
            """{"candidates": [{"content": {"parts": [{"thought": true, "text": "{\"merchant\":\"X\"}"}]}}]}""",
            truncatedCandidate,
        })
        {
            var result = GeminiReceiptRequest.ParseResponse(badResponse, "gemini-2.5-flash");
            Assert.Null(result.Reading);
            Assert.Equal(ReceiptReadings.CouldNotRead, result.FailureReason);
        }
    }

    private static void AssertNullableType(JsonElement property, string primaryType)
    {
        var types = property.GetProperty("type").EnumerateArray().Select(t => t.GetString()!).ToList();
        Assert.Equal(new[] { primaryType, "null" }, types);
    }
}
