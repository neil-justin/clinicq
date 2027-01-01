using System.Data;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Polly.CircuitBreaker;

namespace ClinicApi.Payments;

/// <summary>
/// Leases due pending checkout sessions, asks the provider for state, applies paid, failed, or
/// expired transitions through the payment state machine, and backs off failed or still-pending
/// sessions so one provider outage or stuck session cannot spin the sweep.
/// </summary>
public sealed class PaymentConfirmationSweep(
    ClinicDbContext db,
    IPaymentProvider provider,
    IConfiguration configuration,
    ClinicTime clinicTime)
{
    private readonly int _batchSize = Math.Max(
        1, configuration.GetValue("Payments:Confirmation:BatchSize", 20));
    private readonly int _leaseSeconds = Math.Max(
        1, configuration.GetValue("Payments:Confirmation:LeaseSeconds", 30));
    private readonly int _baseBackoffSeconds = Math.Max(
        1, configuration.GetValue("Payments:Confirmation:BaseBackoffSeconds", 30));
    private readonly int _maxBackoffSeconds = Math.Max(
        Math.Max(1, configuration.GetValue("Payments:Confirmation:BaseBackoffSeconds", 30)),
        configuration.GetValue("Payments:Confirmation:MaxBackoffSeconds", 300));
    private readonly int _staleSessionMinutes = Math.Max(
        1, configuration.GetValue("Payments:Confirmation:StaleSessionMinutes", 60));

    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var transitioned = 0;
        if (provider.IsConfigured)
        {
            var claimed = await ClaimAsync(Guid.NewGuid(), ct);
            for (var index = 0; index < claimed.Count; index++)
            {
                var payment = claimed[index];
                if (string.IsNullOrWhiteSpace(payment.ProviderSessionId) ||
                    payment.ConfirmationLeaseToken is null)
                {
                    continue;
                }

                ProviderSessionState state;
                try
                {
                    state = await provider.GetSessionAsync(payment.ProviderSessionId, ct);
                }
                catch (Exception ex) when (PaymentProviderErrors.IsProviderFailure(ex))
                {
                    await ReleaseForRetryAsync(payment, ct);
                    if (ex is BrokenCircuitException)
                    {
                        foreach (var remaining in claimed.Skip(index + 1))
                            await ReleaseLeaseAsync(remaining, ct);
                        break;
                    }
                    continue;
                }

                var outcome = await ApplyStateAsync(payment, state, ct);
                if (outcome == SweepOutcome.Transitioned)
                    transitioned += 1;
            }
        }

        ClinicMetrics.SetPaymentConfirmationLag(await GetLagSecondsAsync(ct));
        return transitioned;
    }

    public async Task<double> GetLagSecondsAsync(CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        return await db.Database.SqlQueryRaw<double>(
                """
                SELECT COALESCE(
                    MAX(EXTRACT(EPOCH FROM ({0} - COALESCE("ConfirmationNextAttemptAtUtc", "CreatedAtUtc")))),
                    0
                )::double precision AS "Value"
                FROM "Payments"
                WHERE "Status" = 'pending'
                  AND "Provider" = {1}
                  AND "ProviderSessionId" IS NOT NULL
                  AND ("ConfirmationNextAttemptAtUtc" IS NULL OR "ConfirmationNextAttemptAtUtc" <= {0})
                  AND ("ConfirmationLeaseUntilUtc" IS NULL OR "ConfirmationLeaseUntilUtc" <= {0})
                """,
                now,
                provider.Name)
            .SingleAsync(ct)
            .WaitAsync(ct);
    }

    private async Task<IReadOnlyList<Payment>> ClaimAsync(Guid owner, CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        return await db.Payments
            .FromSqlRaw(
                """
                WITH claimed AS (
                    SELECT "Id" FROM "Payments"
                    WHERE "Status" = {0}
                      AND "Provider" = {5}
                      AND "ProviderSessionId" IS NOT NULL
                      AND ("ConfirmationNextAttemptAtUtc" IS NULL OR "ConfirmationNextAttemptAtUtc" <= {1})
                      AND ("ConfirmationLeaseUntilUtc" IS NULL OR "ConfirmationLeaseUntilUtc" <= {1})
                    ORDER BY COALESCE("ConfirmationNextAttemptAtUtc", "CreatedAtUtc")
                    LIMIT {2}
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE "Payments" AS payment
                SET "ConfirmationLeaseOwner" = {3},
                    "ConfirmationLeaseToken" = nextval('"PaymentConfirmationFencingTokenSequence"'),
                    "ConfirmationLeaseUntilUtc" = {1} + make_interval(secs => {4})
                FROM claimed
                WHERE payment."Id" = claimed."Id"
                RETURNING payment.*
                """,
                PaymentStatus.Pending,
                now,
                _batchSize,
                owner,
                _leaseSeconds,
                provider.Name)
            .AsNoTracking()
            .ToListAsync(ct)
            .WaitAsync(ct);
    }

    private async Task<SweepOutcome> ApplyStateAsync(
        Payment claimed,
        ProviderSessionState state,
        CancellationToken ct) =>
        await TransactionRetry.RunAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            await PaymentLocks.LockPaymentAsync(db, claimed.Id, ct);
            var payment = await db.Payments
                .SingleOrDefaultAsync(candidate => candidate.Id == claimed.Id, ct)
                .WaitAsync(ct);
            if (payment is null || payment.ConfirmationLeaseToken != claimed.ConfirmationLeaseToken)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return SweepOutcome.Skipped;
            }

            var now = clinicTime.UtcNow;
            if (payment.Status != PaymentStatus.Pending)
            {
                ClearLease(payment);
                payment.ConfirmationAttempts = 0;
                payment.ConfirmationNextAttemptAtUtc = null;
                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return SweepOutcome.Skipped;
            }

            var nextStatus = state.Status;
            string? providerPaymentId = null;
            switch (state.Status)
            {
                case PaymentStatus.Pending:
                    if (payment.CreatedAtUtc > now.AddMinutes(-_staleSessionMinutes))
                    {
                        ScheduleRetry(payment, now);
                        await db.SaveChangesAsync(ct).WaitAsync(ct);
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return SweepOutcome.Pending;
                    }
                    nextStatus = PaymentStatus.Expired;
                    break;
                case PaymentStatus.Paid:
                    if (state.PaidAmountCentavos is { } paid && paid != payment.AmountCentavos)
                    {
                        PaymentProviderTransitions.RecordDrift(
                            db, payment, now, "reconciliation", "amount_mismatch",
                            new { reportedAmountCentavos = paid, payment.AmountCentavos });
                        ScheduleRetry(payment, now);
                        await db.SaveChangesAsync(ct).WaitAsync(ct);
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return SweepOutcome.Skipped;
                    }
                    if (string.IsNullOrWhiteSpace(state.ProviderPaymentId))
                    {
                        PaymentProviderTransitions.RecordDrift(
                            db, payment, now, "reconciliation", "provider_invalid_response", null);
                        ScheduleRetry(payment, now);
                        await db.SaveChangesAsync(ct).WaitAsync(ct);
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return SweepOutcome.Skipped;
                    }
                    providerPaymentId = state.ProviderPaymentId;
                    break;
                case PaymentStatus.Failed:
                case PaymentStatus.Expired:
                    break;
                default:
                    PaymentProviderTransitions.RecordDrift(
                        db, payment, now, "reconciliation", "provider_unknown_status",
                        new { reportedStatus = state.Status });
                    ScheduleRetry(payment, now);
                    await db.SaveChangesAsync(ct).WaitAsync(ct);
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return SweepOutcome.Skipped;
            }

            PaymentProviderTransitions.ApplyStatus(
                db, payment, nextStatus, providerPaymentId, now, "reconciliation", null);
            ClearLease(payment);
            payment.ConfirmationAttempts = 0;
            payment.ConfirmationNextAttemptAtUtc = null;
            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return SweepOutcome.Transitioned;
        }, () => db.ChangeTracker.Clear(), ct);

    private async Task ReleaseForRetryAsync(Payment payment, CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        var delay = BackoffSeconds(payment.ConfirmationAttempts + 1);
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "Payments"
            SET "ConfirmationLeaseOwner" = NULL,
                "ConfirmationLeaseToken" = NULL,
                "ConfirmationLeaseUntilUtc" = NULL,
                "ConfirmationAttempts" = "ConfirmationAttempts" + 1,
                "ConfirmationNextAttemptAtUtc" = {2} + make_interval(secs => {3})
            WHERE "Id" = {0}
              AND "ConfirmationLeaseToken" = {1}
            """,
            [payment.Id, payment.ConfirmationLeaseToken!.Value, now, delay],
            ct).WaitAsync(ct);
    }

    private async Task ReleaseLeaseAsync(Payment payment, CancellationToken ct)
    {
        if (payment.ConfirmationLeaseToken is null)
            return;
        var now = clinicTime.UtcNow;
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "Payments"
            SET "ConfirmationLeaseOwner" = NULL,
                "ConfirmationLeaseToken" = NULL,
                "ConfirmationLeaseUntilUtc" = NULL,
                "ConfirmationNextAttemptAtUtc" = {2} + make_interval(secs => {3})
            WHERE "Id" = {0}
              AND "ConfirmationLeaseToken" = {1}
            """,
            [payment.Id, payment.ConfirmationLeaseToken.Value, now, _baseBackoffSeconds],
            ct).WaitAsync(ct);
    }

    private void ScheduleRetry(Payment payment, DateTime now)
    {
        payment.ConfirmationAttempts += 1;
        payment.ConfirmationNextAttemptAtUtc = now.AddSeconds(
            BackoffSeconds(payment.ConfirmationAttempts));
        ClearLease(payment);
    }

    private static void ClearLease(Payment payment)
    {
        payment.ConfirmationLeaseOwner = null;
        payment.ConfirmationLeaseToken = null;
        payment.ConfirmationLeaseUntilUtc = null;
    }

    private int BackoffSeconds(int attempts) =>
        (int)Math.Min(
            _maxBackoffSeconds,
            _baseBackoffSeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20)));

    private enum SweepOutcome
    {
        Skipped,
        Pending,
        Transitioned,
    }
}
