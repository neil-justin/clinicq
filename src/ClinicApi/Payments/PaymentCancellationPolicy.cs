using ClinicApi.Domain;

namespace ClinicApi.Payments;

/// <summary>
/// The server rule for cancellation refunds: a booking cancelled before its start time
/// refunds the remaining deposit; later exceptions stay with staff manual refunds.
/// </summary>
public static class PaymentCancellationPolicy
{
    public static bool Covers(DateTime slotStartsAtUtc, DateTime nowUtc) => slotStartsAtUtc > nowUtc;

    public static bool RequiresProviderAction(Payment payment) =>
        payment.Status is PaymentStatus.Pending
            or PaymentStatus.Paid
            or PaymentStatus.PartiallyRefunded;

    public static long RefundableCentavos(Payment payment) =>
        payment.Status is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded
            ? Math.Max(0, payment.AmountCentavos - payment.RefundedCentavos)
            : 0;
}
