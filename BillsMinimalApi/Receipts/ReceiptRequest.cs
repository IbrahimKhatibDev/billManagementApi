using System.Globalization;
using System.Text.Json;
using Anthropic.Models.Beta.Messages;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Receipts;

/// <summary>
/// The one request this app sends to the model, and how its answer is read
/// back. Separate from <see cref="ClaudeReceiptReader"/> so that everything
/// about the request can be tested without a key or a network.
/// </summary>
public static class ReceiptRequest
{
    /// <summary>Lets a request the model declines be re-served by the model
    /// Anthropic recommends for that kind of refusal, inside the same call.</summary>
    public const string FallbackBeta = "server-side-fallback-2026-07-01";

    /// <summary>Room for 200 items and the thinking before them.</summary>
    public const int MaxTokens = 16000;

    /// <summary>
    /// What the model is asked to do, sent after the photos. The categories
    /// are named by <see cref="SpendingCategory"/> member, because that is
    /// what <see cref="Schema"/> allows and what
    /// <see cref="SpendingCategories.TryParse"/> reads back.
    /// </summary>
    public const string Instructions = """
        These photos are one shop receipt. If there is more than one photo, they are parts of the same receipt, in order from top to bottom, and the parts may overlap: read them together and count a line that appears in two photos once.

        Read the receipt and fill in the fields below.

        merchant: The name of the store or business, as a person would say it ("Corner Grocery", not the legal entity or the branch number).

        date: The date of the purchase, written as YYYY-MM-DD. Receipts here are Canadian, and a numeric date can be month/day/year, day/month/year or year/month/day. Use what the receipt makes clear first: a named month, a number above 12 (which can only be the day), a four-digit year written first (as in 2026-12-03), or a French-language receipt, which is usually day first. When the order is still unclear, choose the reading that falls on or before today's date, which is given after these instructions, and is nearest to it. A two-digit year is in the 2000s. If the receipt shows no year, leave date null.

        total: The amount actually charged, with tax and any tip included and discounts taken off. This is the final total, not the subtotal, and not the cash handed over or the change given. A plain number with no currency sign.

        items: Each line item as printed, in the order printed. "name" is the item's text from the receipt. "amount" is what that line cost in all, so a line of 3 at 1.50 is 4.50. A discount, coupon or refund line is an item with a negative amount. Do not include the subtotal, tax, tip, total, payment or change lines. If a line's price cannot be read, give its name with a null amount. If the receipt lists no items, give an empty list.

        category: The one category that best fits the purchase as a whole. Use exactly one of these names:
        - Groceries: food and drink to take home, from a supermarket, grocer, bakery or market.
        - Dining: restaurants, cafes, bars, takeaway and delivered meals.
        - GasTransport: gas and transport, meaning fuel, parking, tolls, public transport, taxis and car repairs.
        - Shopping: clothes, electronics, gifts and general retail.
        - Household: things for the home, such as cleaning supplies, furniture, hardware and garden.
        - Health: pharmacy, doctor, dentist, optician and other medical costs.
        - Entertainment: cinema, events, games, books, music and hobbies.
        - Travel: flights, hotels, car rental and other costs of a trip.
        - Housing: rent, mortgage and home repairs by a contractor.
        - Utilities: electricity, gas, water, internet and phone.
        - Subscriptions: streaming, software, memberships and anything else billed on a schedule.
        - Insurance: any insurance premium.
        - Other: anything that fits none of the above, or when you cannot tell.

        note: One short sentence, written for the person who will check your reading, when there is something they should know: a value you left empty and why, a part of the receipt that was cut off, blurred or faded, or a photo that does not seem to belong. Otherwise null.

        Never guess. If you cannot read a value with confidence, leave it null and say why in note. A wrong amount is worse than an empty one, because the person may save it without noticing. If the photos are not a receipt at all, leave merchant and total null, give an empty items list, and say so in note.
        """;

    /// <summary>
    /// The JSON schema the answer is held to (structured outputs), so it always
    /// parses into a <see cref="RawReceiptReading"/>. Every object closes with
    /// <c>additionalProperties: false</c> and lists every property as required,
    /// which structured outputs demands; "may be empty" is said with a null
    /// type instead.
    /// </summary>
    public static IReadOnlyDictionary<string, JsonElement> Schema { get; } = BuildSchema();

    /// <summary>
    /// The request for these photos: each as a base64 image block, in order,
    /// then the instructions, then today's date, which the instructions refer
    /// to and which is its own block so that <see cref="Instructions"/> stays
    /// a constant; the answer constrained to <see cref="Schema"/>;
    /// effort low, because this is reading rather than reasoning.
    /// </summary>
    public static MessageCreateParams Build(string model, IReadOnlyList<ReceiptImage> images, DateOnly today)
    {
        var content = new List<BetaContentBlockParam>(images.Count + 2);

        foreach (var image in images)
        {
            content.Add(new BetaImageBlockParam
            {
                Source = new BetaBase64ImageSource
                {
                    Data = Convert.ToBase64String(image.Bytes),
                    MediaType = MediaTypeOf(image.ContentType),
                },
            });
        }

        content.Add(new BetaTextBlockParam { Text = Instructions });
        content.Add(new BetaTextBlockParam
        {
            Text = $"Today's date is {today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.",
        });

        return new MessageCreateParams
        {
            Model = model,
            MaxTokens = MaxTokens,
            Betas = [FallbackBeta],
            Fallbacks = new Default(),
            OutputConfig = new BetaOutputConfig
            {
                Effort = Effort.Low,
                Format = new BetaJsonOutputFormat { Schema = Schema },
            },
            Messages = [new BetaUserMessageParam { Content = content }],
        };
    }

    /// <summary>
    /// The model's answer text as a raw reading, or null when it is not the
    /// JSON asked for — which structured outputs rules out, except when the
    /// answer was cut off at the token limit.
    /// </summary>
    public static RawReceiptReading? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RawReceiptReading>(json, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static MediaType MediaTypeOf(string contentType) => contentType switch
    {
        "image/png" => MediaType.ImagePng,
        "image/webp" => MediaType.ImageWebP,
        _ => MediaType.ImageJpeg,
    };

    private static IReadOnlyDictionary<string, JsonElement> BuildSchema()
    {
        static object Nullable(string type) => new { anyOf = new object[] { new { type }, new { type = "null" } } };

        var schema = new
        {
            type = "object",
            properties = new
            {
                merchant = Nullable("string"),
                date = Nullable("string"),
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
            required = new[] { "merchant", "date", "total", "category", "items", "note" },
            additionalProperties = false,
        };

        return JsonSerializer.SerializeToElement(schema)
            .EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.Clone());
    }
}
