namespace ClinicApi.Payments;

public sealed record PaymentCheckoutRequest(Guid BookingId);

public sealed record PaymentRefundRequest(long AmountCentavos);

public sealed record PaymentResponse(
    Guid Id,
    Guid BookingId,
    Guid PatientId,
    string Status,
    long AmountCentavos,
    string Currency,
    long RefundedCentavos,
    string? CheckoutUrl,
    string? ProviderSessionId,
    DateTime CreatedAtUtc,
    DateTime? PaidAtUtc,
    string? PatientName = null,
    DateTime? SlotStartsAtUtc = null);

public sealed record PaymentWebhookDeadLetterResponse(
    Guid Id,
    string Provider,
    string EventId,
    string EventType,
    bool Livemode,
    int Attempts,
    DateTime ReceivedAtUtc,
    DateTime? DeadLetteredAtUtc,
    string? LastError);

public sealed record PaymentCancellationIntentResponse(
    Guid Id,
    Guid PaymentId,
    Guid BookingId,
    Guid PatientId,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? DeadLetteredAtUtc,
    int Attempts,
    string? LastError);
