using System;
using System.ComponentModel.DataAnnotations;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Dtos
{
    public class BillDto
    {
        public long Id { get; set; }

        [Required(ErrorMessage = "Please enter a payee name")]
        public string PayeeName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please enter/select the due date")]
        public DateTime DueDate { get; set; }

        [Required(ErrorMessage = "Please enter the amount that is due.")]
        [Range(0.01, double.MaxValue, ErrorMessage = "Payment due must be positive.")]
        public decimal PaymentDue { get; set; }

        public bool Paid { get; set; }

        [EnumDataType(typeof(SpendingCategory), ErrorMessage = "That is not one of the categories.")]
        public SpendingCategory Category { get; set; }

        public bool IsCardPayment { get; set; }

        /// <summary>Paid with a credit card, so its expense stays Pending until
        /// the card is paid. Never together with <see cref="IsCardPayment"/>.</summary>
        public bool ChargedToCard { get; set; }

        /// <summary>
        /// How the bill repeats, or null. Reported on every read. Honoured on
        /// POST, which starts a series with the bill; ignored on PUT, where
        /// <c>PUT /{id}/repeat</c> is the way to change it.
        /// </summary>
        public BillRepeat? Repeat { get; set; }

        /// <summary>The user who paid this bill, or null while unpaid.
        /// Writable on shared-space paid bills; caller-only in Personal spaces.</summary>
        public string? PaidByUserId { get; set; }

        /// <summary>Display name of <see cref="PaidByUserId"/>, or null while
        /// unpaid. Server-owned: filled on reads and ignored on input.</summary>
        public string? PaidByName { get; set; }

        /// <summary>Space members sharing this bill, sorted by user id. Null in
        /// Personal spaces. On POST in a shared space, null defaults to all
        /// current members; on PUT without a space move, null preserves the
        /// existing split.</summary>
        public List<string>? SplitUserIds { get; set; }

        /// <summary>True when this paid bill in a shared space involves a former
        /// member, locking financial edits. Read-only.</summary>
        public bool IsLockedByFormerMember { get; set; }

        /// <summary>Optional destination space on <c>PUT /restapi/BillDtos/{id}</c>
        /// to move a non-repeating bill between spaces. Ignored on POST and null
        /// on reads.</summary>
        public long? TargetSpaceId { get; set; }

        public int Version { get; set; }
    }
}
