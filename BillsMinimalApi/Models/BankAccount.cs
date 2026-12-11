using System.Text.Json;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// An account files are imported from: a name you chose, whether it is
/// chequing or a card, and the layout it learned from its first file.
/// </summary>
public class BankAccount : IAuditedRecord
{
    private static readonly JsonSerializerOptions LayoutJson = new(JsonSerializerDefaults.Web);

    public long Id { get; set; }

    /// <summary>Stamped from the token and filtered on, as for bills.</summary>
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>1 to 60 characters, unique among the owner's accounts ignoring case.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Changing it affects later imports only.</summary>
    public AccountKind Kind { get; set; }

    /// <summary>The <see cref="ImportLayout"/> as JSON (a jsonb column), or
    /// null until the first import.</summary>
    public string? Layout { get; set; }

    public int Version { get; set; }

    public DateTime CreateTime { get; set; }

    public DateTime? UpdateTime { get; set; }

    /// <summary>The saved layout, or null when there is none or it no longer
    /// reads, so the next file is recognised afresh.</summary>
    public ImportLayout? ReadLayout()
    {
        if (Layout is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ImportLayout>(Layout, LayoutJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void SaveLayout(ImportLayout layout) => Layout = JsonSerializer.Serialize(layout, LayoutJson);
}
