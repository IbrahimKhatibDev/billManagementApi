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

    private static readonly DateOnly Today = new(2026, 12, 9);

    /// <summary>The user message's content blocks, as sent.</summary>
    private static List<JsonElement> ContentOf(params ReceiptImage[] images) => ContentOf(Today, images);

    private static List<JsonElement> ContentOf(DateOnly today, params ReceiptImage[] images)
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", images, today);
        var message = JsonDocument.Parse(Assert.Single(request.Messages).ToString()!).RootElement;

        Assert.Equal("user", message.GetProperty("role").GetString());

        return message.GetProperty("content").EnumerateArray().ToList();
    }

    private static JsonElement OutputConfig() =>
        JsonDocument.Parse(ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }, Today).OutputConfig!.ToString()!).RootElement;

    [Fact]
    public void The_images_come_first_in_the_order_given_then_the_instructions_then_today()
    {
        var content = ContentOf(First, Second, Third);

        Assert.Equal(new[] { "image", "image", "image", "text", "text" }, content.Select(b => b.GetProperty("type").GetString()));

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
    public void One_photo_is_one_image_the_instructions_and_today()
    {
        Assert.Equal(3, ContentOf(First).Count);
    }

    [Fact]
    public void Todays_date_is_the_last_block_and_comes_after_the_instructions()
    {
        var content = ContentOf(First, Second);

        Assert.Equal(ReceiptRequest.Instructions, content[^2].GetProperty("text").GetString());
        Assert.Equal("text", content[^1].GetProperty("type").GetString());
        Assert.Equal("Today's date is 2026-12-09.", content[^1].GetProperty("text").GetString());
    }

    [Fact]
    public void Todays_date_is_the_one_given_written_year_month_day()
    {
        var content = ContentOf(new DateOnly(2027, 3, 4), First);

        Assert.Equal("Today's date is 2027-03-04.", content[^1].GetProperty("text").GetString());
    }

    [Fact]
    public void The_instructions_read_a_date_by_the_receipts_clues_before_guessing()
    {
        Assert.DoesNotContain("month/day/year unless", ReceiptRequest.Instructions);
        Assert.Contains("a named month", ReceiptRequest.Instructions);
        Assert.Contains("a number above 12", ReceiptRequest.Instructions);
        Assert.Contains("four-digit year written first", ReceiptRequest.Instructions);
        Assert.Contains("French", ReceiptRequest.Instructions);
        Assert.Contains("on or before today", ReceiptRequest.Instructions);
        Assert.Contains("nearest", ReceiptRequest.Instructions);
        Assert.Contains("A two-digit year is in the 2000s.", ReceiptRequest.Instructions);
        Assert.Contains("If the receipt shows no year, leave date null.", ReceiptRequest.Instructions);
    }

    [Fact]
    public void The_model_is_the_one_asked_for()
    {
        var request = ReceiptRequest.Build("claude-some-other-model", new[] { First }, Today);

        Assert.Equal("claude-some-other-model", (string)request.Model);
    }

    [Fact]
    public void The_token_limit_is_16000()
    {
        Assert.Equal(16000, ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }, Today).MaxTokens);
    }

    [Fact]
    public void Effort_is_low()
    {
        Assert.Equal("low", OutputConfig().GetProperty("effort").GetString());
    }

    [Fact]
    public void Refusal_fallbacks_are_the_default_ones_behind_their_beta()
    {
        var request = ReceiptRequest.Build("claude-sonnet-5-5", new[] { First }, Today);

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
            new[] { "category", "date", "items", "merchant", "note", "total" },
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
