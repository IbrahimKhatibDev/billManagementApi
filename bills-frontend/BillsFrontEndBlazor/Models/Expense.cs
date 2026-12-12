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

        /// <summary>Negative for a refund. The form edits it through
        /// <see cref="Amount"/> and <see cref="IsRefund"/>.</summary>
        public decimal Total { get; set; }

        private bool _refund;

        /// <summary>
        /// The form's amount: the total without its sign. A phone's decimal
        /// keypad has no minus key, so the sign is a tick instead
        /// (<see cref="IsRefund"/>).
        /// </summary>
        [JsonIgnore]
        [Range(0.01, double.MaxValue, ErrorMessage = "Total must be greater than zero.")]
        public decimal Amount
        {
            get => Math.Abs(Total);
            set => Total = IsRefund ? -Math.Abs(value) : Math.Abs(value);
        }

        /// <summary>Money back. Stored as a negative total. Remembered apart
        /// from the total so it can be ticked before an amount is typed.</summary>
        [JsonIgnore]
        public bool IsRefund
        {
            get => _refund || Total < 0;
            set
            {
                _refund = value;
                Total = value ? -Math.Abs(Total) : Math.Abs(Total);
            }
        }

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

        /// <summary>The user who paid this expense. Writable on shared-space
        /// expenses; server-owned in Personal.</summary>
        public string? PaidByUserId { get; set; }

        /// <summary>Display name of <see cref="PaidByUserId"/>. Filled by the
        /// API; ignored on input.</summary>
        public string? PaidByName { get; set; }

        /// <summary>Space members sharing this expense, sorted by user id. Null
        /// in Personal spaces.</summary>
        public List<string>? SplitUserIds { get; set; }

        /// <summary>True when this expense in a shared space involves a former
        /// member, locking financial edits. Read-only.</summary>
        public bool IsLockedByFormerMember { get; set; }

        /// <summary>Optional destination space on <c>PUT /restapi/expenses/{id}</c>
        /// to move a standalone expense between spaces.</summary>
        public long? TargetSpaceId { get; set; }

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
            IsRefund = IsRefund,
            Category = Category,
            Paid = Paid,
            BillId = BillId,
            PaidByUserId = PaidByUserId,
            PaidByName = PaidByName,
            SplitUserIds = SplitUserIds?.ToList(),
            IsLockedByFormerMember = IsLockedByFormerMember,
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
