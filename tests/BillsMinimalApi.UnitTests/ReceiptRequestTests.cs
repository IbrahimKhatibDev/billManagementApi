using System.Text.Json;
using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;

namespace BillsMinimalApi.UnitTests;

/// <summary>
/// The request sent to the model, checked as the JSON that goes on the wire —
/// built here and never sent, so none of this needs a key or a network.
/// </summary>
public sealed class ReceiptRequestTests
{
    private static readonly ReceiptImage First = new("image/jpeg", new byte[] { 1, 2, 3 });

    private static readonly ReceiptImage Second = new("image/png", new byte[] { 4, 5, 6 });

    private static readonly ReceiptImage Third = new("image/webp", new byte[] { 7, 8, 9 });

    /// <summary>The user message's content blocks, as sent.</summary>
    private static List<JsonElement> ContentOf(params ReceiptImage[] images)
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", images);
        var message = JsonDocument.Parse(Assert.Single(request.Messages).ToString()!).RootElement;

        Assert.Equal("user", message.GetProperty("role").GetString());

        return message.GetProperty("content").EnumerateArray().ToList();
    }

    private static JsonElement OutputConfig() =>
        JsonDocument.Parse(ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }).OutputConfig!.ToString()!).RootElement;

    [Fact]
    public void The_images_come_first_in_the_order_given_then_the_instructions_and_nothing_after()
    {
        var content = ContentOf(First, Second, Third);

        Assert.Equal(new[] { "image", "image", "image", "text" }, content.Select(b => b.GetProperty("type").GetString()));

        var sources = content.Take(3).Select(b => b.GetProperty("source")).ToList();

        Assert.All(sources, source => Assert.Equal("base64", source.GetProperty("type").GetString()));
        Assert.Equal(
            new[] { "image/jpeg", "image/png", "image/webp" },
            sources.Select(source => source.GetProperty("media_type").GetString()));
        Assert.Equal(
            new[] { First, Second, Third }.Select(image => Convert.ToBase64String(image.Bytes)),
            sources.Select(source => source.GetProperty("data").GetString()));

        Assert.Equal(ReceiptRequest.Instructions, content[3].GetProperty("text").GetString());
    }

    [Fact]
    public void One_photo_is_one_image_and_the_instructions()
    {
        Assert.Equal(2, ContentOf(First).Count);
    }

    [Fact]
    public void The_instructions_are_the_last_block_and_no_text_block_gives_todays_date()
    {
        var content = ContentOf(First, Second);

        Assert.Equal("text", content[^1].GetProperty("type").GetString());
        Assert.Equal(ReceiptRequest.Instructions, content[^1].GetProperty("text").GetString());

        foreach (var block in content.Where(b => b.GetProperty("type").GetString() == "text"))
        {
            Assert.DoesNotContain("Today's date", block.GetProperty("text").GetString());
        }
    }

    [Fact]
    public void The_instructions_leave_the_choice_between_day_first_and_month_first_to_the_app()
    {
        Assert.Contains("a named month", ReceiptRequest.Instructions);
        Assert.Contains("a number above 12", ReceiptRequest.Instructions);
        Assert.Contains("four-digit year written first", ReceiptRequest.Instructions);
        Assert.Contains("French", ReceiptRequest.Instructions);
        Assert.Contains("dateOrderClear", ReceiptRequest.Instructions);
        Assert.Contains("Do not mention the order of the date in note", ReceiptRequest.Instructions);
        Assert.DoesNotContain("on or before today", ReceiptRequest.Instructions);
        Assert.Contains("A two-digit year is in the 2000s.", ReceiptRequest.Instructions);
        Assert.Contains("If the receipt shows no year, leave date null.", ReceiptRequest.Instructions);
    }

    [Fact]
    public void The_schema_asks_whether_the_date_order_is_clear()
    {
        var schema = OutputConfig().GetProperty("format").GetProperty("schema");

        Assert.Equal(
            "boolean",
            schema.GetProperty("properties").GetProperty("dateOrderClear").GetProperty("type").GetString());
        Assert.Contains(
            "dateOrderClear",
            schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public void The_model_is_the_one_asked_for()
    {
        var request = ReceiptRequest.Build("claude-some-other-model", new[] { First });

        Assert.Equal("claude-some-other-model", (string)request.Model);
    }

    [Fact]
    public void The_token_limit_is_16000()
    {
        Assert.Equal(16000, ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }).MaxTokens);
    }

    [Fact]
    public void Effort_is_low()
    {
        Assert.Equal("low", OutputConfig().GetProperty("effort").GetString());
    }

    [Fact]
    public void Refusal_fallbacks_are_the_default_ones_behind_their_beta()
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", new[] { First });

        Assert.Equal("\"default\"", request.Fallbacks!.ToString());
        Assert.Equal(new[] { "server-side-fallback-2026-07-01" }, request.Betas!.Select(beta => beta.Raw()));
    }

    [Fact]
    public void The_answer_is_held_to_a_json_schema()
    {
        var format = OutputConfig().GetProperty("format");

        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.Equal("object", format.GetProperty("schema").GetProperty("type").GetString());
    }

    [Fact]
    public void The_schemas_category_is_exactly_the_13_member_names()
    {
        var category = OutputConfig().GetProperty("format").GetProperty("schema")
            .GetProperty("properties").GetProperty("category");

        var allowed = category.GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToList();

        Assert.Equal("string", category.GetProperty("type").GetString());
        Assert.Equal(13, allowed.Count);
        Assert.Equal(Enum.GetNames<SpendingCategory>().Order(), allowed.Order());
    }

    [Fact]
    public void Every_object_in_the_schema_is_closed_and_requires_all_its_properties()
    {
        // Structured outputs refuses a schema that does not do both.
        var schema = OutputConfig().GetProperty("format").GetProperty("schema");
        var item = schema.GetProperty("properties").GetProperty("items").GetProperty("items");

        foreach (var obj in new[] { schema, item })
        {
            Assert.False(obj.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(
                obj.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order(),
                obj.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).Order());
        }

        Assert.Equal(
            new[] { "category", "date", "dateOrderClear", "items", "merchant", "note", "total" },
            schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact]
    public void The_instructions_name_every_category_by_member_name()
    {
        foreach (var name in Enum.GetNames<SpendingCategory>())
        {
            Assert.Contains($"- {name}: ", ReceiptRequest.Instructions);
        }
    }

    [Fact]
    public void The_instructions_cover_what_the_spec_fixes()
    {
        Assert.Contains("YYYY-MM-DD", ReceiptRequest.Instructions);
        Assert.Contains("amount actually charged", ReceiptRequest.Instructions);
        Assert.Contains("negative amount", ReceiptRequest.Instructions);
        Assert.Contains("Never guess", ReceiptRequest.Instructions);
        Assert.Contains("parts of the same receipt, in order", ReceiptRequest.Instructions);
    }

    [Fact]
    public void An_answer_that_follows_the_schema_parses()
    {
        var reading = ReceiptRequest.Parse("""
            {
              "merchant": "Corner Grocery",
              "date": "2026-12-03",
              "total": 47.49,
              "category": "Groceries",
              "items": [
                { "name": "Bananas", "amount": 1.2 },
                { "name": "Smudged", "amount": null }
              ],
              "note": null
            }
            """);

        Assert.NotNull(reading);
        Assert.Equal("Corner Grocery", reading.Merchant);
        Assert.Equal("2026-12-03", reading.Date);
        Assert.Equal(47.49m, reading.Total);
        Assert.Equal("Groceries", reading.Category);
        Assert.Equal(2, reading.Items!.Count);
        Assert.Equal(1.2m, reading.Items[0].Amount);
        Assert.Null(reading.Items[1].Amount);
        Assert.Null(reading.Note);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("I can't read this.")]
    [InlineData("{ \"merchant\": \"Cut off at the token li")]
    public void An_answer_that_is_not_the_json_asked_for_is_no_reading(string? answer)
    {
        Assert.Null(ReceiptRequest.Parse(answer));
    }

    [Fact]
    public async Task With_no_key_reading_says_it_is_not_set_up()
    {
        var result = await new UnconfiguredReceiptReader().ReadAsync(new[] { First }, CancellationToken.None);

        Assert.Null(result.Reading);
        Assert.Equal("Receipt reading isn't set up on this server.", result.FailureReason);
    }
}
