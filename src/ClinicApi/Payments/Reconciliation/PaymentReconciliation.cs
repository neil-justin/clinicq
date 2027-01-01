using System.Data;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;

namespace ClinicApi.Payments;

/// <summary>
/// Runs the leased confirmation sweep for pending checkout sessions, then compares recent
/// non-pending payment records with provider state and records mismatches as drift.
/// </summary>
public sealed class PaymentReconciliation(
    ClinicDbContext db,
    PaymentConfirmationSweep confirmationSweep,
    IPaymentProvider provider,
    IConfiguration configuration,
    ClinicTime clinicTime)
{
    private readonly int _batchSize = Math.Max(1, configuration.GetValue("Payments:Reconciliation:BatchSize", 20));
    private readonly int _windowHours = Math.Max(1, configuration.GetValue("Payments:Reconciliation:WindowHours", 24));

    public async Task<int> ReconcileOnceAsync(CancellationToken ct)
    {
        await confirmationSweep.SweepOnceAsync(ct);
        if (!provider.IsConfigured)
            return 0;

        var now = clinicTime.UtcNow;
        var cutoff = now.AddHours(-_windowHours);
        db.ChangeTracker.Clear();
        var candidates = await db.Payments.AsNoTracking()
            .Where(payment => payment.Provider == provider.Name &&
                payment.ProviderSessionId != null &&
                payment.Status != PaymentStatus.Pending &&
                payment.UpdatedAtUtc >= cutoff)
            .OrderByDescending(payment => payment.UpdatedAtUtc)
            .Select(payment => new { payment.Id, payment.ProviderSessionId })
            .Take(_batchSize)
            .ToListAsync(ct)
            .WaitAsync(ct);

        var drifts = 0;
        foreach (var candidate in candidates)
        {
            ProviderSessionState state;
            try
            {
                state = await provider.GetSessionAsync(candidate.ProviderSessionId!, ct);
            }
            catch (Exception ex) when (PaymentProviderErrors.IsProviderFailure(ex))
            {
                continue;
            }

            var found = await ReconcilePaymentAsync(candidate.Id, state, ct);
            drifts += found;
        }

        return drifts;
    }

    private async Task<int> ReconcilePaymentAsync(
        Guid paymentId,
        ProviderSessionState state,
        CancellationToken ct) =>
        await TransactionRetry.RunAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            await PaymentLocks.LockPaymentAsync(db, paymentId, ct);
            var payment = await db.Payments
                .SingleOrDefaultAsync(candidate => candidate.Id == paymentId, ct)
                .WaitAsync(ct);
            if (payment is null)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return 0;
            }

            var attemptDrifts = 0;
            var now = clinicTime.UtcNow;
            var local = payment.Status;
            switch (state.Status)
            {
                case PaymentStatus.Pending:
                    if (local != PaymentStatus.Pending)
                    {
                        var cancelled = local == PaymentStatus.Expired &&
                            await db.PaymentCancellationIntents.AsNoTracking().AnyAsync(
                                intent => intent.PaymentId == payment.Id && intent.CompletedAtUtc != null, ct)
                                .WaitAsync(ct);
                        if (!cancelled)
                        {
                            RecordDrift(payment, now, "provider_state_pending", local);
                            attemptDrifts += 1;
                        }
                    }
                    break;
                case PaymentStatus.Paid:
                    if (local == PaymentStatus.Pending)
                    {
                        if (state.PaidAmountCentavos is { } paid && paid != payment.AmountCentavos)
                        {
                            RecordDrift(payment, now, "amount_mismatch", local,
                                new { reportedAmountCentavos = paid, payment.AmountCentavos });
                            attemptDrifts += 1;
                        }
                        else if (string.IsNullOrWhiteSpace(state.ProviderPaymentId))
                        {
                            RecordDrift(payment, now, "provider_invalid_response", local);
                            attemptDrifts += 1;
                        }
                        else
                        {
                            PaymentProviderTransitions.ApplyStatus(
                                db, payment, PaymentStatus.Paid, state.ProviderPaymentId, now, "reconciliation", null);
                        }
                    }
                    else if (local is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        if (state.PaidAmountCentavos is { } paid && paid != payment.AmountCentavos)
                        {
                            RecordDrift(payment, now, "amount_mismatch", local,
                                new { reportedAmountCentavos = paid, payment.AmountCentavos });
                            attemptDrifts += 1;
                        }
                        else if (!string.IsNullOrWhiteSpace(state.ProviderPaymentId) &&
                            !string.Equals(state.ProviderPaymentId, payment.ProviderPaymentId, StringComparison.Ordinal))
                        {
                            RecordDrift(payment, now, "payment_reference_mismatch", local,
                                new
                                {
                                    localProviderPaymentId = payment.ProviderPaymentId,
                                    reportedProviderPaymentId = state.ProviderPaymentId,
                                });
                            attemptDrifts += 1;
                        }
                    }
                    else
                    {
                        RecordDrift(payment, now, "state_conflict", local,
                            new { reportedStatus = PaymentStatus.Paid });
                        attemptDrifts += 1;
                    }
                    break;
                case PaymentStatus.Failed:
                    if (local == PaymentStatus.Pending)
                    {
                        PaymentProviderTransitions.ApplyStatus(
                            db, payment, PaymentStatus.Failed, null, now, "reconciliation", null);
                    }
                    else if (local is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        RecordDrift(payment, now, "state_conflict", local,
                            new { reportedStatus = PaymentStatus.Failed });
                        attemptDrifts += 1;
                    }
                    break;
                case PaymentStatus.Expired:
                    if (local == PaymentStatus.Pending)
                    {
                        PaymentProviderTransitions.ApplyStatus(
                            db, payment, PaymentStatus.Expired, null, now, "reconciliation", null);
                    }
                    else if (local is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded)
                    {
                        RecordDrift(payment, now, "state_conflict", local,
                            new { reportedStatus = PaymentStatus.Expired });
                        attemptDrifts += 1;
                    }
                    break;
                default:
                    RecordDrift(payment, now, "provider_unknown_status", local,
                        new { reportedStatus = state.Status });
                    attemptDrifts += 1;
                    break;
            }

            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return attemptDrifts;
        }, () => db.ChangeTracker.Clear(), ct);

    private void RecordDrift(Payment payment, DateTime now, string code, string localStatus, object? extra = null)
    {
        PaymentProviderTransitions.RecordDrift(
            db, payment, now, "reconciliation", code,
            new { localStatus, extra });
    }
}
