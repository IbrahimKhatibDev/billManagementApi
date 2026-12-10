using System;
using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models
{
    public class Bill : IAuditedRecord
    {
        public long Id { get; set; }

        /// <summary>
        /// The <see cref="AppUser"/> this bill belongs to. Server-owned: it is
        /// stamped from the bearer token in
        /// <c>AppDbContext.StampAuditFields</c>, never accepted from a client,
        /// and never changed after the insert. It is absent from
        /// <c>BillDto</c> for the same reason.
        /// </summary>
        public string OwnerId { get; set; } = string.Empty;

        public string PayeeName { get; set; } = string.Empty;

        public DateTime DueDate { get; set; }

        public decimal PaymentDue { get; set; }

        public bool Paid { get; set; }

        /// <summary>
        /// What this bill is spending on. Every paid bill is recorded as an
        /// expense in this category — see <c>BillSpending</c>.
        /// </summary>
        public SpendingCategory Category { get; set; }

        /// <summary>
        /// This bill pays off a credit card. Its charges are already expenses of
        /// their own, so paying it records no spending: counting it would count
        /// the same purchases twice.
        /// </summary>
        public bool IsCardPayment { get; set; }

        /// <summary>
        /// The series this bill belongs to, or null for a one-off. See
        /// <see cref="BillSeries"/>.
        /// </summary>
        public long? SeriesId { get; set; }

        public BillSeries? Series { get; set; }

        /// <summary>
        /// Paid with a credit card. Its expense is Pending — spending on credit —
        /// until it is marked paid on the Spending page. Never together with
        /// <see cref="IsCardPayment"/>, which marks a bill that pays a card off.
        /// </summary>
        public bool ChargedToCard { get; set; }

        public int Version { get; set; }

        public DateTime CreateTime { get; set; }

        public DateTime? UpdateTime { get; set; }
    }
}
