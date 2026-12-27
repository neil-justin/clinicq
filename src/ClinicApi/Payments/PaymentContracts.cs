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
    DateTime? PaidAtUtc);
