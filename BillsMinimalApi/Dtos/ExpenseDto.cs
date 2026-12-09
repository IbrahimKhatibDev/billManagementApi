using System.ComponentModel.DataAnnotations;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Dtos;

public class ExpenseDto
{
    public long Id { get; set; }

    [Required(ErrorMessage = "Please enter the store.")]
    [MaxLength(255)]
    public string Merchant { get; set; } = string.Empty;

    /// <summary>Nullable so a missing date is a 400 rather than 1 January of
    /// the year 1: [Required] cannot fail on a non-nullable DateTime.</summary>
    [Required(ErrorMessage = "Please enter the date.")]
    public DateTime? Date { get; set; }

    [Range(0.01, double.MaxValue, ErrorMessage = "The total must be positive.")]
    public decimal Total { get; set; }

    [EnumDataType(typeof(SpendingCategory), ErrorMessage = "That is not one of the categories.")]
    public SpendingCategory Category { get; set; }

    public bool Paid { get; set; }

    /// <summary>Set by the server for an expense recorded by paying a bill.
    /// Ignored on the way in — a client cannot claim a bill's spending.</summary>
    public long? BillId { get; set; }

    [MaxLength(200, ErrorMessage = "An expense can have at most 200 items.")]
    public List<ExpenseItemDto> Items { get; set; } = new();

    /// <summary>The expense's receipt photos, in receipt order — each one is
    /// served by <c>GET /restapi/receipt-photos/{id}</c>. Read-only: filled on
    /// every read and ignored on the way in, because photos are added and
    /// removed through their own routes.</summary>
    public long[] PhotoIds { get; set; } = Array.Empty<long>();

    public int Version { get; set; }
}

public class ExpenseItemDto
{
    [Required(ErrorMessage = "Every item needs a name.")]
    [MaxLength(255)]
    public string Name { get; set; } = string.Empty;

    /// <summary>May be negative: coupons and discount lines.</summary>
    public decimal Amount { get; set; }
}
