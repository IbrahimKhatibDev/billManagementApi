namespace BillsMinimalApi.Models;

/// <summary>
/// Idempotency log of Stripe webhook events already processed by the billing
/// sync service.
/// </summary>
public class ProcessedStripeEvent
{
    public string EventId { get; set; } = string.Empty;

    public string EventType { get; set; } = string.Empty;

    public DateTime ProcessedAt { get; set; }
}
