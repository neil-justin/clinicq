using System.Data;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Polly.CircuitBreaker;

namespace ClinicApi.Payments;

/// <summary>
/// Leases due cancellation intents and either expires the pending checkout session or refunds
/// the remaining deposit once, handling a checkout that completes while cancellation runs.
/// </summary>
public sealed class PaymentCancellationSweep(
    ClinicDbContext db,
    IPaymentProvider provider,
    IConfiguration configuration,
    ClinicTime clinicTime)
{
    private readonly int _batchSize = Math.Max(
        1, configuration.GetValue("Payments:Cancellation:BatchSize", 20));
    private readonly int _leaseSeconds = Math.Max(
        1, configuration.GetValue("Payments:Cancellation:LeaseSeconds", 30));
    private readonly int _baseBackoffSeconds = Math.Max(
        1, configuration.GetValue("Payments:Cancellation:BaseBackoffSeconds", 30));
    private readonly int _maxBackoffSeconds = Math.Max(
        Math.Max(1, configuration.GetValue("Payments:Cancellation:BaseBackoffSeconds", 30)),
        configuration.GetValue("Payments:Cancellation:MaxBackoffSeconds", 300));
    private readonly int _maxAttempts = Math.Max(
        1, configuration.GetValue("Payments:Cancellation:MaxAttempts", 5));

    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var completed = 0;
        if (provider.IsConfigured)
        {
            var claimed = await ClaimAsync(Guid.NewGuid(), ct);
            for (var index = 0; index < claimed.Count; index++)
            {
                var intent = claimed[index];
                if (intent.LeaseToken is null)
                    continue;

                try
                {
                    var outcome = await ApplyAsync(intent, ct);
                    if (outcome == CancellationOutcome.Completed)
                        completed += 1;
                }
                catch (Exception ex) when (PaymentProviderErrors.IsProviderFailure(ex))
                {
                    await RecordFailureAsync(intent, "provider_unavailable", ct);
                    if (ex is BrokenCircuitException)
                    {
                        foreach (var remaining in claimed.Skip(index + 1))
                            await ReleaseLeaseAsync(remaining, ct);
                        break;
                    }
                }
            }
        }

        ClinicMetrics.SetPaymentCancellationRefundLag(await GetLagSecondsAsync(ct));
        return completed;
    }

    public async Task<double> GetLagSecondsAsync(CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        return await db.Database.SqlQueryRaw<double>(
                """
                SELECT COALESCE(
                    MAX(EXTRACT(EPOCH FROM ({0} - COALESCE("NextAttemptAtUtc", "CreatedAtUtc")))),
                    0
                )::double precision AS "Value"
                FROM "PaymentCancellationIntents"
                WHERE "CompletedAtUtc" IS NULL
                  AND "DeadLetteredAtUtc" IS NULL
                  AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {0})
                  AND ("LeaseUntilUtc" IS NULL OR "LeaseUntilUtc" <= {0})
                """,
                now)
            .SingleAsync(ct)
            .WaitAsync(ct);
    }

    public async Task<bool> ReplayDeadLetterAsync(Guid intentId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = clinicTime.UtcNow;
        var updated = await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "PaymentCancellationIntents"
            SET "DeadLetteredAtUtc" = NULL,
                "Attempts" = 0,
                "LastError" = NULL,
                "NextAttemptAtUtc" = {1},
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LeaseUntilUtc" = NULL,
                "UpdatedAtUtc" = {1}
            WHERE "Id" = {0}
              AND "DeadLetteredAtUtc" IS NOT NULL
              AND "CompletedAtUtc" IS NULL
            """,
            [intentId, now],
            ct).WaitAsync(ct);
        return updated > 0;
    }

    private async Task<IReadOnlyList<PaymentCancellationIntent>> ClaimAsync(Guid owner, CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        return await db.PaymentCancellationIntents
            .FromSqlRaw(
                """
                WITH claimed AS (
                    SELECT "Id" FROM "PaymentCancellationIntents"
                    WHERE "CompletedAtUtc" IS NULL
                      AND "DeadLetteredAtUtc" IS NULL
                      AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {0})
                      AND ("LeaseUntilUtc" IS NULL OR "LeaseUntilUtc" <= {0})
                    ORDER BY COALESCE("NextAttemptAtUtc", "CreatedAtUtc")
                    LIMIT {1}
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE "PaymentCancellationIntents" AS intent
                SET "LeaseOwner" = {2},
                    "LeaseToken" = nextval('"PaymentCancellationFencingTokenSequence"'),
                    "LeaseUntilUtc" = {0} + make_interval(secs => {3}),
                    "UpdatedAtUtc" = {0}
                FROM claimed
                WHERE intent."Id" = claimed."Id"
                RETURNING intent.*
                """,
                now,
                _batchSize,
                owner,
                _leaseSeconds)
            .AsNoTracking()
            .ToListAsync(ct)
            .WaitAsync(ct);
    }

    private async Task<CancellationOutcome> ApplyAsync(
        PaymentCancellationIntent claimed,
        CancellationToken ct) =>
        await TransactionRetry.RunAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            await PaymentLocks.LockPaymentAsync(db, claimed.PaymentId, ct);
            var leaseToken = await db.Database
                .SqlQueryRaw<long?>(
                    """SELECT "LeaseToken" AS "Value" FROM "PaymentCancellationIntents" WHERE "Id" = {0}""",
                    claimed.Id)
                .SingleOrDefaultAsync(ct)
                .WaitAsync(ct);
            if (leaseToken != claimed.LeaseToken)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return CancellationOutcome.Skipped;
            }

            var payment = await db.Payments
                .SingleOrDefaultAsync(candidate => candidate.Id == claimed.PaymentId, ct)
                .WaitAsync(ct);
            var now = clinicTime.UtcNow;
            if (payment is null)
            {
                if (!await CompleteIntentAsync(claimed, now, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Skipped;
                }
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return CancellationOutcome.Completed;
            }

            if (payment.Status == PaymentStatus.Pending)
            {
                if (string.IsNullOrWhiteSpace(payment.ProviderSessionId))
                {
                    if (!await DeadLetterAsync(
                            claimed, payment, now, "provider_session_missing", null, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Skipped;
                }

                var state = await provider.GetSessionAsync(payment.ProviderSessionId, ct);
                if (state.Status == PaymentStatus.Paid)
                {
                    if (state.PaidAmountCentavos is { } paid && paid != payment.AmountCentavos)
                    {
                        if (!await DeadLetterAsync(
                                claimed, payment, now, "payment_amount_mismatch",
                                new { reportedAmountCentavos = paid, payment.AmountCentavos }, ct))
                        {
                            await transaction.RollbackAsync(ct).WaitAsync(ct);
                            return CancellationOutcome.Skipped;
                        }
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }

                    if (string.IsNullOrWhiteSpace(state.ProviderPaymentId))
                    {
                        if (!await DeadLetterAsync(
                                claimed, payment, now, "provider_invalid_response", null, ct))
                        {
                            await transaction.RollbackAsync(ct).WaitAsync(ct);
                            return CancellationOutcome.Skipped;
                        }
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }

                    PaymentProviderTransitions.ApplyStatus(
                        db, payment, PaymentStatus.Paid, state.ProviderPaymentId, now, "cancellation", null);
                }
                else if (state.Status == PaymentStatus.Failed)
                {
                    PaymentProviderTransitions.ApplyStatus(
                        db, payment, PaymentStatus.Failed, null, now, "cancellation", null);
                    if (!await CompleteIntentAsync(claimed, now, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await db.SaveChangesAsync(ct).WaitAsync(ct);
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Completed;
                }
                else if (state.Status is PaymentStatus.Pending or PaymentStatus.Expired)
                {
                    PaymentProviderTransitions.ApplyStatus(
                        db, payment, PaymentStatus.Expired, null, now, "cancellation", null);
                    if (!await CompleteIntentAsync(claimed, now, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await db.SaveChangesAsync(ct).WaitAsync(ct);
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Completed;
                }
                else
                {
                    if (!await DeadLetterAsync(
                            claimed, payment, now, "provider_unknown_status",
                            new { reportedStatus = state.Status }, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Skipped;
                }
            }

            if (payment.Status is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded)
            {
                var amountCentavos = PaymentCancellationPolicy.RefundableCentavos(payment);
                if (amountCentavos <= 0)
                {
                    if (!await CompleteIntentAsync(claimed, now, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await db.SaveChangesAsync(ct).WaitAsync(ct);
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Completed;
                }

                if (string.IsNullOrWhiteSpace(payment.ProviderPaymentId))
                {
                    if (!await DeadLetterAsync(
                            claimed, payment, now, "provider_payment_reference_missing", null, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Skipped;
                }

                var idempotencyKey = IdempotencyKey(claimed);
                var refund = await provider.RefundAsync(
                    payment.ProviderPaymentId, amountCentavos, idempotencyKey, ct);

                var existing = await db.PaymentLedgerEntries.AsNoTracking()
                    .FirstOrDefaultAsync(entry =>
                        entry.Kind == PaymentLedgerEntry.RefundKind &&
                        (entry.IdempotencyKey == idempotencyKey ||
                         entry.ProviderReference == refund.ProviderRefundId), ct)
                    .WaitAsync(ct);
                if (existing is not null)
                {
                    if (existing.PaymentId != payment.Id || existing.AmountCentavos != -amountCentavos)
                    {
                        if (!await DeadLetterAsync(
                                claimed, payment, now, "refund_reference_conflict",
                                new
                                {
                                    providerRefundId = refund.ProviderRefundId,
                                    recordedCentavos = existing.AmountCentavos,
                                    requestedCentavos = amountCentavos,
                                }, ct))
                        {
                            await transaction.RollbackAsync(ct).WaitAsync(ct);
                            return CancellationOutcome.Skipped;
                        }
                        await transaction.CommitAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }

                    if (!await CompleteIntentAsync(claimed, now, ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return CancellationOutcome.Skipped;
                    }
                    await transaction.CommitAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Completed;
                }

                if (!await CompleteIntentAsync(claimed, now, ct))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return CancellationOutcome.Skipped;
                }

                var refundedTotal = payment.RefundedCentavos + amountCentavos;
                var next = PaymentStateMachine.Transition(
                    payment.Status,
                    PaymentStateMachine.AfterRefund(payment.AmountCentavos, refundedTotal));
                payment.Status = next;
                payment.RefundedCentavos = refundedTotal;
                payment.UpdatedAtUtc = now;
                payment.Version += 1;
                db.PaymentLedgerEntries.Add(new PaymentLedgerEntry(
                    ClinicId.New(),
                    payment.Id,
                    payment.BookingId,
                    payment.PatientId,
                    PaymentLedgerEntry.RefundKind,
                    -amountCentavos,
                    refund.ProviderRefundId,
                    idempotencyKey,
                    now));
                AuditTrail.AddSystem(
                    db, null, now, "cancellation", "payment.refunded", "Payment", payment.Id,
                    payment.PatientId,
                    new
                    {
                        payment.BookingId,
                        amountCentavos,
                        providerRefundId = refund.ProviderRefundId,
                    });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return CancellationOutcome.Completed;
            }

            if (!await CompleteIntentAsync(claimed, now, ct))
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return CancellationOutcome.Skipped;
            }
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return CancellationOutcome.Completed;
        }, () => db.ChangeTracker.Clear(), ct);

    private async Task<bool> CompleteIntentAsync(
        PaymentCancellationIntent intent,
        DateTime now,
        CancellationToken ct) =>
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "PaymentCancellationIntents"
            SET "CompletedAtUtc" = {2},
                "UpdatedAtUtc" = {2},
                "NextAttemptAtUtc" = NULL,
                "LastError" = NULL,
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LeaseUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "CompletedAtUtc" IS NULL
              AND "DeadLetteredAtUtc" IS NULL
            """,
            [intent.Id, intent.LeaseToken!.Value, now],
            ct).WaitAsync(ct) > 0;

    private async Task<bool> DeadLetterAsync(
        PaymentCancellationIntent intent,
        Payment payment,
        DateTime now,
        string code,
        object? details,
        CancellationToken ct)
    {
        var updated = await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "PaymentCancellationIntents"
            SET "DeadLetteredAtUtc" = {2},
                "Attempts" = "Attempts" + 1,
                "LastError" = {3},
                "UpdatedAtUtc" = {2},
                "NextAttemptAtUtc" = NULL,
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LeaseUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "CompletedAtUtc" IS NULL
              AND "DeadLetteredAtUtc" IS NULL
            """,
            [intent.Id, intent.LeaseToken!.Value, now, Truncate(code)],
            ct).WaitAsync(ct);
        if (updated == 0)
            return false;
        PaymentProviderTransitions.RecordDrift(
            db, payment, now, "cancellation", code, details);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return true;
    }

    private async Task RecordFailureAsync(
        PaymentCancellationIntent intent,
        string code,
        CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        var attempts = intent.Attempts + 1;
        if (attempts >= _maxAttempts)
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                UPDATE "PaymentCancellationIntents"
                SET "Attempts" = {2},
                    "LastError" = {3},
                    "DeadLetteredAtUtc" = {4},
                    "UpdatedAtUtc" = {4},
                    "NextAttemptAtUtc" = NULL,
                    "LeaseOwner" = NULL,
                    "LeaseToken" = NULL,
                    "LeaseUntilUtc" = NULL
                WHERE "Id" = {0}
                  AND "LeaseToken" = {1}
                  AND "CompletedAtUtc" IS NULL
                  AND "DeadLetteredAtUtc" IS NULL
                """,
                [intent.Id, intent.LeaseToken!.Value, attempts, Truncate(code), now],
                ct).WaitAsync(ct);
            return;
        }

        var nextAttemptAtUtc = now.AddSeconds(BackoffSeconds(attempts));
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "PaymentCancellationIntents"
            SET "Attempts" = {2},
                "LastError" = {3},
                "NextAttemptAtUtc" = {4},
                "UpdatedAtUtc" = {5},
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LeaseUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "CompletedAtUtc" IS NULL
              AND "DeadLetteredAtUtc" IS NULL
            """,
            [intent.Id, intent.LeaseToken!.Value, attempts, Truncate(code), nextAttemptAtUtc, now],
            ct).WaitAsync(ct);
    }

    private async Task ReleaseLeaseAsync(PaymentCancellationIntent intent, CancellationToken ct)
    {
        if (intent.LeaseToken is null)
            return;
        var now = clinicTime.UtcNow;
        await db.Database.ExecuteSqlRawAsync(
            """
            UPDATE "PaymentCancellationIntents"
            SET "UpdatedAtUtc" = {2},
                "NextAttemptAtUtc" = {3},
                "LeaseOwner" = NULL,
                "LeaseToken" = NULL,
                "LeaseUntilUtc" = NULL
            WHERE "Id" = {0}
              AND "LeaseToken" = {1}
              AND "CompletedAtUtc" IS NULL
              AND "DeadLetteredAtUtc" IS NULL
            """,
            [intent.Id, intent.LeaseToken.Value, now, now.AddSeconds(_baseBackoffSeconds)],
            ct).WaitAsync(ct);
    }

    private static string IdempotencyKey(PaymentCancellationIntent intent) =>
        $"cancel-refund:{intent.Id:N}";

    private int BackoffSeconds(int attempts) =>
        (int)Math.Min(
            _maxBackoffSeconds,
            _baseBackoffSeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20)));

    private static string Truncate(string code) =>
        code.Length > 500 ? code[..500] : code;

    private enum CancellationOutcome
    {
        Skipped,
        Completed,
    }
}
