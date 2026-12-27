namespace ClinicApi.Domain;

public static class PaymentStatus
{
    public const string Pending = "pending";
    public const string Paid = "paid";
    public const string PartiallyRefunded = "partially_refunded";
    public const string Refunded = "refunded";
    public const string Failed = "failed";
    public const string Expired = "expired";
}

/// <summary>Owns the legal payment state transitions so no caller invents a new path.</summary>
public static class PaymentStateMachine
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Allowed =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [PaymentStatus.Pending] = new HashSet<string>(StringComparer.Ordinal)
            {
                PaymentStatus.Paid,
                PaymentStatus.Failed,
                PaymentStatus.Expired,
            },
            [PaymentStatus.Paid] = new HashSet<string>(StringComparer.Ordinal)
            {
                PaymentStatus.PartiallyRefunded,
                PaymentStatus.Refunded,
            },
            [PaymentStatus.PartiallyRefunded] = new HashSet<string>(StringComparer.Ordinal)
            {
                PaymentStatus.PartiallyRefunded,
                PaymentStatus.Refunded,
            },
        };

    public static bool CanTransition(string from, string to) =>
        Allowed.TryGetValue(from, out var next) && next.Contains(to);

    public static string Transition(string from, string to) =>
        CanTransition(from, to)
            ? to
            : throw new InvalidOperationException($"Payment cannot move from {from} to {to}.");

    public static string AfterRefund(long amountCentavos, long refundedCentavos)
    {
        if (amountCentavos <= 0 || refundedCentavos <= 0 || refundedCentavos > amountCentavos)
            throw new ArgumentOutOfRangeException(nameof(refundedCentavos));
        return refundedCentavos == amountCentavos
            ? PaymentStatus.Refunded
            : PaymentStatus.PartiallyRefunded;
    }
}

public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid BookingId { get; set; }
    public Guid PatientId { get; set; }
    public string Provider { get; set; } = "";
    public string Status { get; set; } = PaymentStatus.Pending;
    public long AmountCentavos { get; set; }
    public string Currency { get; set; } = Money.Php;
    public long RefundedCentavos { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string? ProviderSessionId { get; set; }
    public string? ProviderPaymentId { get; set; }
    public string? CheckoutUrl { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public DateTime? PaidAtUtc { get; set; }
    public int ConfirmationAttempts { get; set; }
    public DateTime? ConfirmationNextAttemptAtUtc { get; set; }
    public Guid? ConfirmationLeaseOwner { get; set; }
    public long? ConfirmationLeaseToken { get; set; }
    public DateTime? ConfirmationLeaseUntilUtc { get; set; }
    public long Version { get; set; } = 1;

    public Money Amount => Money.FromCentavos(AmountCentavos, Currency);

    public Money Refunded => Money.FromCentavos(RefundedCentavos, Currency);

    public Money Remaining => Amount.Subtract(Refunded);
}
