using System.ComponentModel.DataAnnotations;
using BillsMinimalApi.Contracts;

namespace BillsFrontEndBlazor.Models
{
    public class Bill
    {
        // long, not int: the API models Id as long, and any value above
        // int.MaxValue would otherwise fail to deserialize — taking the whole
        // list request down with it, not just the one row.
        public long Id { get; set; }

        [Required(ErrorMessage = "Payee name is required.")]
        public string PayeeName { get; set; } = string.Empty;

        // Nullable on purpose: [Required] on a non-nullable DateTime can never
        // fail, because an unset value is still a valid DateTime. The
        // nullability is what makes client-side validation work at all.
        [Required(ErrorMessage = "Due date is required.")]
        public DateTime? DueDate { get; set; }

        [Range(0.01, double.MaxValue, ErrorMessage = "Amount must be greater than zero.")]
        public decimal PaymentDue { get; set; }

        public bool Paid { get; set; }

        public SpendingCategory Category { get; set; }

        public bool IsCardPayment { get; set; }

        /// <summary>Paid with a credit card; its spending stays pending until
        /// the card is paid.</summary>
        public bool ChargedToCard { get; set; }

        /// <summary>How the bill repeats, or null. Sent on create, which starts a
        /// series; the API ignores it on update.</summary>
        public BillRepeat? Repeat { get; set; }

        /// <summary>The user who paid this bill, or null while unpaid.
        /// Writable on shared-space paid bills; server-owned in Personal.</summary>
        public string? PaidByUserId { get; set; }

        /// <summary>Display name of <see cref="PaidByUserId"/>, or null while
        /// unpaid. Filled by the API; ignored on input.</summary>
        public string? PaidByName { get; set; }

        /// <summary>Space members sharing this bill, sorted by user id. Null in
        /// Personal spaces.</summary>
        public List<string>? SplitUserIds { get; set; }

        /// <summary>True when this paid bill in a shared space involves a former
        /// member, locking financial edits. Read-only.</summary>
        public bool IsLockedByFormerMember { get; set; }

        /// <summary>Optional destination space on <c>PUT /restapi/BillDtos/{id}</c>
        /// to move a non-repeating bill between spaces.</summary>
        public long? TargetSpaceId { get; set; }

        public int Version { get; set; }
    }
}
