using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Tests;

/// <summary>Made-up bank files, and the calls that read them.</summary>
public static class BankFiles
{
    /// <summary>
    /// A chequing export with a header and month/day/year dates, purchases
    /// negative. Its rows are lines 2 to 6: pay, a coffee, groceries, a
    /// transfer, and a bill payment.
    /// </summary>
    public static readonly string Chequing = Csv(
        "Date,Description,Amount",
        "12/01/2026,PAYROLL DEPOSIT MAPLE CORP,2150.00",
        "12/03/2026,TIM HORTONS #1234 TORONTO ON,-4.35",
        "12/04/2026,LOBLAWS 1029 TORONTO ON,-84.12",
        "12/05/2026,TRANSFER TO SAVINGS,-500.00",
        "12/14/2026,BILL PAYMENT ROGERS,-85.00");

    /// <summary>
    /// A credit card export with a header, purchases positive. Its rows are
    /// lines 2 to 6: a coffee, a refund, a payment onto the card, and two
    /// subscriptions.
    /// </summary>
    public static readonly string Card = Csv(
        "Date,Description,Amount",
        "12/03/2026,TIM HORTONS #1234 TORONTO ON,4.35",
        "12/04/2026,BOOKSHOP 22 TORONTO ON,-42.99",
        "12/05/2026,PAYMENT - THANK YOU,-500.00",
        "12/20/2026,NETFLIX.COM,16.99",
        "12/21/2026,SPOTIFY,11.99");

    public static string Csv(params string[] lines) => string.Join("\n", lines) + "\n";

    /// <summary>The read route's form: the file, the account and, when given,
    /// a layout as JSON.</summary>
    public static MultipartFormDataContent Form(byte[] bytes, long accountId, ImportLayout? layout = null)
    {
        var form = new MultipartFormDataContent();

        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "statement.csv");

        form.Add(new StringContent(accountId.ToString(CultureInfo.InvariantCulture)), "accountId");

        if (layout is not null)
        {
            form.Add(new StringContent(JsonSerializer.Serialize(layout, JsonSerializerOptions.Web)), "layout");
        }

        return form;
    }

    public static Task<HttpResponseMessage> PostReadAsync(
        HttpClient client, long accountId, string csv, ImportLayout? layout = null) =>
        client.PostAsync(Routes.ImportRead, Form(Encoding.UTF8.GetBytes(csv), accountId, layout));

    public static async Task<ImportReading> ReadAsync(
        HttpClient client, long accountId, string csv, ImportLayout? layout = null)
    {
        var response = await PostReadAsync(client, accountId, csv, layout);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImportReading>())!;
    }

    /// <summary>What Import sends for <paramref name="reading"/>: every row as
    /// the preview leaves it, after ticking or unticking the rows
    /// <paramref name="toggle"/> picks.</summary>
    public static ImportRequest Request(long accountId, ImportReading reading, Func<ImportRowDto, bool>? toggle = null)
    {
        var rows = reading.Rows.Select(r => new ImportPreviewRow(r)).ToList();

        foreach (var row in rows.Where(r => toggle?.Invoke(r.Row) == true))
        {
            row.Toggle();
        }

        return new ImportRequest
        {
            AccountId = accountId,
            Layout = reading.Layout,
            Rows = rows.Select(r => r.ToDecision()).ToList(),
        };
    }

    public static Task<HttpResponseMessage> PostImportAsync(HttpClient client, ImportRequest request) =>
        client.PostAsJsonAsync(Routes.Imports, request);

    public static async Task<ImportOutcome> ImportAsync(HttpClient client, ImportRequest request)
    {
        var response = await PostImportAsync(client, request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ImportOutcome>())!;
    }

    /// <summary>Reads <paramref name="csv"/> and imports it as the preview
    /// suggests.</summary>
    public static async Task<ImportOutcome> ReadAndImportAsync(
        HttpClient client, long accountId, string csv, Func<ImportRowDto, bool>? toggle = null)
    {
        var reading = await ReadAsync(client, accountId, csv);
        return await ImportAsync(client, Request(accountId, reading, toggle));
    }
}
