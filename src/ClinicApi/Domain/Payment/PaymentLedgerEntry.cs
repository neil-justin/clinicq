namespace ClinicApi.Domain;

/// <summary>Immutable money movement for one payment; positive is money received, negative is refunded.</summary>
public sealed record PaymentLedgerEntry(
    Guid Id,
    Guid PaymentId,
    Guid BookingId,
    Guid PatientId,
    string Kind,
    long AmountCentavos,
    string? ProviderReference,
    string? IdempotencyKey,
    DateTime OccurredAtUtc)
{
    public const string DepositPaidKind = "deposit_paid";
    public const string RefundKind = "refund";
}
