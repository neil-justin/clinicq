namespace ClinicApi.Domain;

/// <summary>
/// Durable record of one verified provider webhook event. Only identifiers, amounts, and a
/// payload hash are stored; raw provider payloads can carry patient billing details.
/// </summary>
public sealed class PaymentWebhookEvent
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = "";
    public string EventId { get; set; } = "";
    public string EventType { get; set; } = "";
    public bool Livemode { get; set; }
    public string PayloadHash { get; set; } = "";
    public string? ProviderSessionId { get; set; }
    public string? ProviderPaymentId { get; set; }
    public string? ProviderRefundId { get; set; }
    public long? AmountCentavos { get; set; }
    public string? Currency { get; set; }
    public string? RefundStatus { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? DeadLetteredAtUtc { get; set; }
    public string? LastError { get; set; }
}
