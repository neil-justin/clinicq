using System.Data;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ClinicApi.Payments;

public enum WebhookIngestResult
{
    Accepted,
    Duplicate,
    Ignored,
}

public enum WebhookEventOutcome
{
    Skipped,
    Processed,
    Deferred,
    DeadLettered,
}

/// <summary>
/// Stores verified provider webhook events, applies them through the payment state machine,
/// defers out-of-order events, parks unprocessable events in dead-letter state, and replays them.
/// </summary>
public sealed class PaymentWebhookProcessor(
    ClinicDbContext db,
    IConfiguration configuration,
    ClinicTime clinicTime)
{
    private readonly int _maxAttempts = Math.Max(1, configuration.GetValue("Payments:Webhook:MaxAttempts", 5));
    private readonly int _backoffSeconds = Math.Max(1, configuration.GetValue("Payments:Webhook:BackoffSeconds", 2));
    private readonly int _leaseSeconds = Math.Max(1, configuration.GetValue("Payments:Webhook:LeaseSeconds", 30));
    private readonly int _batchSize = Math.Max(1, configuration.GetValue("Payments:Webhook:BatchSize", 20));

    private static readonly HashSet<string> SupportedTypes = new(StringComparer.Ordinal)
    {
        ProviderWebhookEventTypes.PaymentPaid,
        ProviderWebhookEventTypes.RefundUpdated,
    };

    public static bool IsSupportedType(string type) => SupportedTypes.Contains(type);

    public async Task<WebhookIngestResult> IngestAsync(
        string providerName,
        ProviderWebhookEvent webhookEvent,
        string payloadHash,
        HttpRequest? request,
        CancellationToken ct)
    {
        if (!IsSupportedType(webhookEvent.Type))
            return WebhookIngestResult.Ignored;

        var now = clinicTime.UtcNow;
        var record = new PaymentWebhookEvent
        {
            Id = ClinicId.New(),
            Provider = providerName,
            EventId = webhookEvent.EventId,
            EventType = webhookEvent.Type,
            Livemode = webhookEvent.Livemode,
            PayloadHash = payloadHash,
            ProviderSessionId = webhookEvent.ProviderSessionId,
            ProviderPaymentId = webhookEvent.ProviderPaymentId,
            ProviderRefundId = webhookEvent.ProviderRefundId,
            AmountCentavos = webhookEvent.AmountCentavos,
            Currency = webhookEvent.Currency,
            RefundStatus = webhookEvent.RefundStatus,
            ReceivedAtUtc = now,
            Attempts = 0,
            NextAttemptAtUtc = now,
        };

        db.PaymentWebhookEvents.Add(record);
        try
        {
            await db.SaveChangesAsync(ct).WaitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" } violation &&
                  violation.ConstraintName == "UX_PaymentWebhookEvents_Provider_EventId")
        {
            db.ChangeTracker.Clear();
            return WebhookIngestResult.Duplicate;
        }

        await ProcessEventByIdAsync(record.Id, request, ct);
        return WebhookIngestResult.Accepted;
    }

    public async Task<int> ProcessPendingOnceAsync(CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        await using var claim = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var ids = await db.Database
            .SqlQueryRaw<Guid>(
                """
                WITH claimed AS (
                    SELECT "Id" FROM "PaymentWebhookEvents"
                    WHERE "ProcessedAtUtc" IS NULL
                      AND "DeadLetteredAtUtc" IS NULL
                      AND ("NextAttemptAtUtc" IS NULL OR "NextAttemptAtUtc" <= {2})
                    ORDER BY "ReceivedAtUtc"
                    LIMIT {0}
                    FOR UPDATE SKIP LOCKED
                )
                UPDATE "PaymentWebhookEvents" AS event
                SET "NextAttemptAtUtc" = {2} + make_interval(secs => {1})
                FROM claimed
                WHERE event."Id" = claimed."Id"
                RETURNING event."Id" AS "Value"
                """,
                _batchSize,
                _leaseSeconds,
                now)
            .ToListAsync(ct)
            .WaitAsync(ct);
        await claim.CommitAsync(ct).WaitAsync(ct);

        var processed = 0;
        foreach (var id in ids)
        {
            var outcome = await ProcessEventByIdAsync(id, null, ct);
            if (outcome == WebhookEventOutcome.Processed)
                processed += 1;
        }

        return processed;
    }

    public async Task<bool> ReplayDeadLetterAsync(Guid eventId, HttpRequest? request, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var record = await db.PaymentWebhookEvents
            .SingleOrDefaultAsync(candidate => candidate.Id == eventId, ct)
            .WaitAsync(ct);
        if (record is null || record.DeadLetteredAtUtc is null || record.ProcessedAtUtc is not null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return false;
        }

        record.DeadLetteredAtUtc = null;
        record.Attempts = 0;
        record.LastError = null;
        record.NextAttemptAtUtc = clinicTime.UtcNow;
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);

        await ProcessEventByIdAsync(eventId, request, ct);
        return true;
    }

    private async Task<WebhookEventOutcome> ProcessEventByIdAsync(
        Guid eventId,
        HttpRequest? request,
        CancellationToken ct)
    {
        string? paidProviderPaymentId = null;
        var outcome = await TransactionRetry.RunAsync(async () =>
        {
            db.ChangeTracker.Clear();
            paidProviderPaymentId = null;
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            var record = await db.PaymentWebhookEvents
                .SingleOrDefaultAsync(candidate => candidate.Id == eventId, ct)
                .WaitAsync(ct);
            if (record is null || record.ProcessedAtUtc is not null || record.DeadLetteredAtUtc is not null)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return WebhookEventOutcome.Skipped;
            }

            var now = clinicTime.UtcNow;
            var application = await ApplyEventAsync(record, now, request, ct);
            if (application.Outcome == WebhookEventOutcome.Skipped)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return WebhookEventOutcome.Skipped;
            }

            if (application.Outcome == WebhookEventOutcome.Processed)
            {
                record.ProcessedAtUtc = now;
                record.Attempts += 1;
                record.NextAttemptAtUtc = null;
                record.LastError = null;
                if (record.EventType == ProviderWebhookEventTypes.PaymentPaid)
                    paidProviderPaymentId = record.ProviderPaymentId;
            }
            else if (application.Outcome == WebhookEventOutcome.Deferred)
            {
                record.Attempts += 1;
                record.LastError = Truncate(application.Reason);
                if (record.Attempts >= _maxAttempts)
                {
                    record.DeadLetteredAtUtc = now;
                    record.NextAttemptAtUtc = null;
                    application = application with { Outcome = WebhookEventOutcome.DeadLettered };
                }
                else
                {
                    record.NextAttemptAtUtc = now.AddSeconds(_backoffSeconds * record.Attempts);
                }
            }
            else
            {
                record.DeadLetteredAtUtc = now;
                record.Attempts += 1;
                record.NextAttemptAtUtc = null;
                record.LastError = Truncate(application.Reason);
            }

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return application.Outcome;
        }, () => db.ChangeTracker.Clear(), ct);

        if (outcome == WebhookEventOutcome.Processed && paidProviderPaymentId is not null)
            await DrainPendingRefundsAsync(paidProviderPaymentId, request, ct);

        return outcome;
    }

    private async Task DrainPendingRefundsAsync(
        string providerPaymentId,
        HttpRequest? request,
        CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var ids = await db.PaymentWebhookEvents.AsNoTracking()
            .Where(record => record.ProcessedAtUtc == null
                && record.DeadLetteredAtUtc == null
                && record.ProviderPaymentId == providerPaymentId
                && record.EventType == ProviderWebhookEventTypes.RefundUpdated)
            .OrderBy(record => record.ReceivedAtUtc)
            .Select(record => record.Id)
            .Take(_batchSize)
            .ToListAsync(ct)
            .WaitAsync(ct);
        foreach (var id in ids)
            await ProcessEventByIdAsync(id, request, ct);
    }

    private async Task<EventApplication> ApplyEventAsync(
        PaymentWebhookEvent record,
        DateTime now,
        HttpRequest? request,
        CancellationToken ct)
    {
        if (record.EventType == ProviderWebhookEventTypes.PaymentPaid)
            return await ApplyPaidAsync(record, now, request, ct);
        return await ApplyRefundAsync(record, now, request, ct);
    }

    private async Task<EventApplication> ApplyPaidAsync(
        PaymentWebhookEvent record,
        DateTime now,
        HttpRequest? request,
        CancellationToken ct)
    {
        var sessionId = record.ProviderSessionId;
        if (string.IsNullOrWhiteSpace(sessionId))
            return Dead("invalid_payload");
        var paymentId = await db.Payments.AsNoTracking()
            .Where(payment => payment.ProviderSessionId == sessionId && payment.Provider == record.Provider)
            .Select(payment => (Guid?)payment.Id)
            .SingleOrDefaultAsync(ct)
            .WaitAsync(ct);
        if (paymentId is null)
            return Dead("payment_not_found");

        await PaymentLocks.LockPaymentAsync(db, paymentId.Value, ct);
        var payment = await db.Payments
            .SingleOrDefaultAsync(candidate => candidate.Id == paymentId.Value, ct)
            .WaitAsync(ct);
        if (payment is null)
            return Dead("payment_not_found");

        if (string.IsNullOrWhiteSpace(record.ProviderPaymentId) ||
            record.AmountCentavos is null ||
            string.IsNullOrWhiteSpace(record.Currency))
        {
            return Dead("invalid_payload");
        }

        if (record.AmountCentavos.Value != payment.AmountCentavos ||
            !string.Equals(record.Currency, payment.Currency, StringComparison.Ordinal))
        {
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "webhook_amount_mismatch",
                new
                {
                    expectedAmountCentavos = payment.AmountCentavos,
                    reportedAmountCentavos = record.AmountCentavos.Value,
                    expectedCurrency = payment.Currency,
                    reportedCurrency = record.Currency,
                },
                request);
            return Dead("amount_mismatch");
        }

        if (payment.Status == PaymentStatus.Pending)
        {
            PaymentProviderTransitions.ApplyStatus(
                db, payment, PaymentStatus.Paid, record.ProviderPaymentId, now, "provider", request);
            return Processed();
        }

        if (payment.Status is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
        {
            if (string.Equals(payment.ProviderPaymentId, record.ProviderPaymentId, StringComparison.Ordinal))
                return Processed();
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "payment_reference_mismatch",
                new
                {
                    localProviderPaymentId = payment.ProviderPaymentId,
                    reportedProviderPaymentId = record.ProviderPaymentId,
                },
                request);
            return Dead("payment_reference_mismatch");
        }

        PaymentProviderTransitions.RecordDrift(
            db, payment, now, "provider", "webhook_state_conflict",
            new { localStatus = payment.Status, reportedStatus = PaymentStatus.Paid },
            request);
        return Dead("state_conflict");
    }

    private async Task<EventApplication> ApplyRefundAsync(
        PaymentWebhookEvent record,
        DateTime now,
        HttpRequest? request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(record.ProviderRefundId) ||
            string.IsNullOrWhiteSpace(record.ProviderPaymentId))
        {
            return Dead("invalid_payload");
        }

        var status = record.RefundStatus ?? "";
        if (!string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase))
            {
                var paymentId = await db.Payments.AsNoTracking()
                    .Where(payment => payment.ProviderPaymentId == record.ProviderPaymentId)
                    .Select(payment => (Guid?)payment.Id)
                    .SingleOrDefaultAsync(ct)
                    .WaitAsync(ct);
                if (paymentId is not null)
                {
                    var prior = await db.PaymentLedgerEntries.AsNoTracking()
                        .SingleOrDefaultAsync(entry =>
                            entry.Kind == PaymentLedgerEntry.RefundKind &&
                            entry.ProviderReference == record.ProviderRefundId, ct)
                        .WaitAsync(ct);
                    if (prior is not null)
                    {
                        var failedPayment = await db.Payments.AsNoTracking()
                            .SingleAsync(candidate => candidate.Id == paymentId.Value, ct)
                            .WaitAsync(ct);
                        PaymentProviderTransitions.RecordDrift(
                            db, failedPayment, now, "provider", "refund_failed_after_recorded",
                            new { providerRefundId = record.ProviderRefundId }, request);
                    }
                }
            }

            return Processed();
        }

        if (record.AmountCentavos is null or <= 0 || string.IsNullOrWhiteSpace(record.Currency))
            return Dead("invalid_payload");

        var matchedPaymentId = await db.Payments.AsNoTracking()
            .Where(payment => payment.ProviderPaymentId == record.ProviderPaymentId)
            .Select(payment => (Guid?)payment.Id)
            .SingleOrDefaultAsync(ct)
            .WaitAsync(ct);
        if (matchedPaymentId is null)
            return Deferred("payment_not_found");

        await PaymentLocks.LockPaymentAsync(db, matchedPaymentId.Value, ct);
        var payment = await db.Payments
            .SingleOrDefaultAsync(candidate => candidate.Id == matchedPaymentId.Value, ct)
            .WaitAsync(ct);
        if (payment is null)
            return Deferred("payment_not_found");

        var existing = await db.PaymentLedgerEntries.AsNoTracking()
            .SingleOrDefaultAsync(entry =>
                entry.Kind == PaymentLedgerEntry.RefundKind &&
                entry.ProviderReference == record.ProviderRefundId, ct)
            .WaitAsync(ct);
        if (existing is not null)
        {
            if (existing.PaymentId == payment.Id && existing.AmountCentavos == -record.AmountCentavos.Value)
                return Processed();
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "refund_reference_conflict",
                new
                {
                    providerRefundId = record.ProviderRefundId,
                    recordedCentavos = existing.AmountCentavos,
                    reportedCentavos = record.AmountCentavos.Value,
                },
                request);
            return Dead("refund_reference_conflict");
        }

        if (payment.Status == PaymentStatus.Pending)
            return Deferred("payment_not_paid");
        if (payment.Status is PaymentStatus.Failed or PaymentStatus.Expired)
        {
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "refund_state_conflict",
                new { localStatus = payment.Status, providerRefundId = record.ProviderRefundId },
                request);
            return Dead("state_conflict");
        }

        if (!string.Equals(record.Currency, payment.Currency, StringComparison.Ordinal))
        {
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "refund_currency_mismatch",
                new { expectedCurrency = payment.Currency, reportedCurrency = record.Currency },
                request);
            return Dead("refund_currency_mismatch");
        }

        var remaining = payment.AmountCentavos - payment.RefundedCentavos;
        if (record.AmountCentavos.Value > remaining)
        {
            PaymentProviderTransitions.RecordDrift(
                db, payment, now, "provider", "refund_exceeds_remaining",
                new
                {
                    remainingCentavos = remaining,
                    reportedCentavos = record.AmountCentavos.Value,
                    providerRefundId = record.ProviderRefundId,
                },
                request);
            return Dead("refund_exceeds_remaining");
        }

        var refundedTotal = payment.RefundedCentavos + record.AmountCentavos.Value;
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
            -record.AmountCentavos.Value,
            record.ProviderRefundId,
            null,
            now));
        AuditTrail.AddSystem(
            db, request, now, "provider", "payment.refunded", "Payment", payment.Id, payment.PatientId,
            new
            {
                payment.BookingId,
                amountCentavos = record.AmountCentavos.Value,
                providerRefundId = record.ProviderRefundId,
            });
        return Processed();
    }

    private static EventApplication Processed() => new(WebhookEventOutcome.Processed, null);

    private static EventApplication Deferred(string reason) => new(WebhookEventOutcome.Deferred, reason);

    private static EventApplication Dead(string reason) => new(WebhookEventOutcome.DeadLettered, reason);

    private static string Truncate(string? reason) =>
        reason is null ? "" : reason.Length > 500 ? reason[..500] : reason;

    private sealed record EventApplication(WebhookEventOutcome Outcome, string? Reason);
}
