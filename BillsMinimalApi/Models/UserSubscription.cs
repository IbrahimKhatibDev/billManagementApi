using BillsMinimalApi.Contracts;

namespace BillsMinimalApi.Models;

/// <summary>
/// Persisted Stripe subscription state for an <see cref="AppUser"/> (1-to-1,
/// not space-scoped). A missing row means <see cref="SubscriptionStatus.None"/>
/// (<see cref="PlanTier.Free"/>).
/// </summary>
public class UserSubscription
{
    public string UserId { get; set; } = string.Empty;

    public string? StripeCustomerId { get; set; }

    public string? StripeSubscriptionId { get; set; }

    public string? StripePriceId { get; set; }

    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.None;

    public DateTime? CurrentPeriodStart { get; set; }

    public DateTime? CurrentPeriodEnd { get; set; }

    public bool CancelAtPeriodEnd { get; set; }

    public DateTime? LastStripeEventCreated { get; set; }

    public DateTime UpdatedAt { get; set; }
}
