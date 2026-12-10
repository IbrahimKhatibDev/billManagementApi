using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    /// <summary>
    /// One expense as the Spending page holds it, and the add/edit form's model.
    /// The validation attributes are the form's; the API checks again.
    /// </summary>
    public class Expense
    {
        public long Id { get; set; }

        [Required(ErrorMessage = "Store is required.")]
        public string Merchant { get; set; } = string.Empty;

        // Nullable so [Required] can fail — see Bill.DueDate.
        [Required(ErrorMessage = "Date is required.")]
        public DateTime? Date { get; set; }

        [Range(0.01, double.MaxValue, ErrorMessage = "Total must be greater than zero.")]
        public decimal Total { get; set; }

        public SpendingCategory Category { get; set; }

        /// <summary>Paid by default: a receipt in hand is money already gone.
        /// Untick it for a charge still on a card.</summary>
        public bool Paid { get; set; } = true;

        public long? BillId { get; set; }

        public List<ExpenseItem> Items { get; set; } = new();

        /// <summary>The expense's receipt photos, in receipt order. Each is
        /// shown through this app's own <c>/receipt-photo/{id}</c>. Set by the
        /// API; it ignores whatever is sent back.</summary>
        public long[] PhotoIds { get; set; } = Array.Empty<long>();

        public int Version { get; set; }

        /// <summary>Recorded by paying a bill, so edited through the bill.</summary>
        [JsonIgnore]
        public bool IsFromBill => BillId is not null;

        /// <summary>
        /// A deep copy for the edit form, so Cancel leaves the row on the page
        /// exactly as it was — the form binds straight to its model.
        /// </summary>
        public Expense Copy() => new()
        {
            Id = Id,
            Merchant = Merchant,
            Date = Date,
            Total = Total,
            Category = Category,
            Paid = Paid,
            BillId = BillId,
            Version = Version,
            PhotoIds = PhotoIds.ToArray(),
            Items = Items.Select(i => new ExpenseItem { Name = i.Name, Amount = i.Amount }).ToList(),
        };
    }

    public class ExpenseItem
    {
        public string Name { get; set; } = string.Empty;

        public decimal Amount { get; set; }
    }
}
