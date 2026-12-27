using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Payments;

public static class PaymentLocks
{
    public static Task LockBookingForPaymentAsync(ClinicDbContext db, Guid bookingId, CancellationToken ct)
    {
        var key = $"payment-booking:{bookingId:N}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({key}))", ct).WaitAsync(ct);
    }

    public static Task LockPaymentAsync(ClinicDbContext db, Guid paymentId, CancellationToken ct)
    {
        var key = $"payment:{paymentId:N}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({key}))", ct).WaitAsync(ct);
    }
}

public static class PaymentProviderErrors
{
    public static bool IsProviderFailure(Exception exception) =>
        exception is HttpRequestException
            or TimeoutException
            or Polly.Timeout.TimeoutRejectedException
            or Polly.CircuitBreaker.BrokenCircuitException;
}

/// <summary>Applies provider-observed state changes through the payment state machine with system audit.</summary>
public static class PaymentProviderTransitions
{
    public static void ApplyStatus(
        ClinicDbContext db,
        Payment current,
        string nextStatus,
        string? providerPaymentId,
        DateTime now,
        string actorRole,
        HttpRequest? request)
    {
        var next = PaymentStateMachine.Transition(current.Status, nextStatus);
        current.Status = next;
        current.UpdatedAtUtc = now;
        current.Version += 1;
        if (next == PaymentStatus.Paid)
        {
            if (string.IsNullOrWhiteSpace(providerPaymentId))
                throw new InvalidOperationException("A paid transition requires a provider payment reference.");
            current.PaidAtUtc = now;
            current.ProviderPaymentId = providerPaymentId;
            db.PaymentLedgerEntries.Add(new PaymentLedgerEntry(
                ClinicId.New(),
                current.Id,
                current.BookingId,
                current.PatientId,
                PaymentLedgerEntry.DepositPaidKind,
                current.AmountCentavos,
                providerPaymentId,
                null,
                now));
        }

        var action = next == PaymentStatus.Paid
            ? "payment.paid"
            : next == PaymentStatus.Failed ? "payment.failed" : "payment.expired";
        AuditTrail.AddSystem(
            db, request, now, actorRole, action, "Payment", current.Id, current.PatientId,
            new { current.BookingId });
    }

    public static void RecordDrift(
        ClinicDbContext db,
        Payment payment,
        DateTime now,
        string actorRole,
        string code,
        object? details = null,
        HttpRequest? request = null)
    {
        ClinicMetrics.RecordPaymentDrift();
        AuditTrail.AddSystem(
            db, request, now, actorRole, "payment.drift", "Payment", payment.Id, payment.PatientId,
            new { payment.BookingId, code, details });
    }
}
