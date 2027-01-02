using ClinicApi.Security;
using ClinicApi.Slots;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Payments;

internal static class PaymentEndpoints
{
    public static RouteGroupBuilder MapPaymentEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/payments/checkout", CreatePaymentCheckoutAsync)
            .Accepts<PaymentCheckoutRequest>("application/json")
            .Produces<PaymentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(ClinicAuth.PatientSelfPolicy);
        v1.MapGet("/payments", ListPaymentsAsync)
            .Produces<PagedResponse<PaymentResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization();
        v1.MapGet("/payments/{id:guid}", GetPaymentAsync)
            .Produces<PaymentResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization();
        v1.MapPost("/payments/{id:guid}/confirm", ConfirmPaymentAsync)
            .Produces<PaymentResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization();
        v1.MapPost("/payments/{id:guid}/refunds", RefundPaymentAsync)
            .Accepts<PaymentRefundRequest>("application/json")
            .Produces<PaymentResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapPost("/payments/webhooks/{provider}", ReceivePaymentWebhookAsync)
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        v1.MapGet("/payments/webhooks/dead-letters", ListPaymentWebhookDeadLettersAsync)
            .Produces<PagedResponse<PaymentWebhookDeadLetterResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapPost("/payments/webhooks/dead-letters/{id:guid}/replay", ReplayPaymentWebhookDeadLetterAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapGet("/payments/cancellation-intents", ListPaymentCancellationIntentsAsync)
            .Produces<PagedResponse<PaymentCancellationIntentResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        v1.MapPost("/payments/cancellation-intents/{id:guid}/replay", ReplayPaymentCancellationIntentAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.ClinicOperationsPolicy);
        return v1;
    }

    private static async Task<IResult> ListPaymentsAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.Payments.AsNoTracking();
        if (!CanAccessClinicOperations(user))
        {
            if (PatientId(user) is not { } patientId)
                return Problem(403, "forbidden", "Only the patient or staff can list payments.");
            query = query.Where(payment => payment.PatientId == patientId);
        }

        var total = await query.CountAsync(ct).WaitAsync(ct);
        var rows = await query
            .OrderByDescending(payment => payment.CreatedAtUtc).ThenBy(payment => payment.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(payment => new PaymentResponse(
                payment.Id,
                payment.BookingId,
                payment.PatientId,
                payment.Status,
                payment.AmountCentavos,
                payment.Currency,
                payment.RefundedCentavos,
                payment.CheckoutUrl,
                payment.ProviderSessionId,
                payment.CreatedAtUtc,
                payment.PaidAtUtc))
            .ToListAsync(ct)
            .WaitAsync(ct);
        var patientIds = rows.Select(row => row.PatientId).Distinct().ToList();
        var patientNames = await db.Patients.AsNoTracking()
            .Where(patient => patientIds.Contains(patient.Id))
            .Select(patient => new { patient.Id, patient.Name })
            .ToDictionaryAsync(patient => patient.Id, patient => patient.Name, ct)
            .WaitAsync(ct);
        var bookingIds = rows.Select(row => row.BookingId).Distinct().ToList();
        var bookingTimes = await db.Bookings.AsNoTracking()
            .Where(booking => bookingIds.Contains(booking.Id))
            .Select(booking => new { booking.Id, booking.SlotStartsAtUtc })
            .ToDictionaryAsync(booking => booking.Id, booking => booking.SlotStartsAtUtc, ct)
            .WaitAsync(ct);
        var items = rows.Select(row => row with
        {
            PatientName = patientNames.GetValueOrDefault(row.PatientId, "Patient"),
            SlotStartsAtUtc = bookingTimes.TryGetValue(row.BookingId, out var startsAt) ? startsAt : null,
        }).ToList();
        return Results.Json(new PagedResponse<PaymentResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> GetPaymentAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        ClinicDbContext writeDb,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var payment = await db.Payments.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
            .WaitAsync(ct);
        if (payment is null || (!CanAccessClinicOperations(user) && payment.PatientId != PatientId(user)))
            return Problem(404, "payment_not_found", "No payment with that id.");

        AuditTrail.Add(
            writeDb, request, user, clinicTime.UtcNow, "payment.viewed", "Payment", payment.Id, payment.PatientId);
        await writeDb.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.Json(ToPaymentResponse(payment), JsonOptions);
    }

    private static async Task<IResult> CreatePaymentCheckoutAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        IPaymentProvider provider,
        IOptions<PaymentsOptions> options,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var key = request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key))
            return Problem(400, "missing_idempotency_key", "Send an Idempotency-Key header.");

        PaymentCheckoutRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<PaymentCheckoutRequest>(
                request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.BookingId == Guid.Empty)
            return Problem(400, "invalid_body", "Body must contain bookingId.");
        var patientId = PatientId(user);
        if (patientId is null)
            return Problem(403, "forbidden", "Only the booking's patient can start a deposit.");
        if (!provider.IsConfigured)
            return Problem(503, "payment_provider_unconfigured", "The payment provider is not configured on this service.");

        var settings = options.Value;
        var deposit = Money.FromCentavos(settings.DepositCentavos, settings.Currency);
        var now = clinicTime.UtcNow;
        var booking = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.Id == parsed.BookingId && candidate.PatientId == patientId.Value, ct)
            .WaitAsync(ct);
        if (booking is null)
            return Problem(404, "booking_not_found", "No booking with that id.");
        if (booking.SlotStartsAtUtc <= now)
            return Problem(409, "booking_not_active", "The booking is no longer upcoming.");

        var body = parsed;
        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                await PaymentLocks.LockBookingForPaymentAsync(db, body.BookingId, ct);

                var existing = await db.Payments.AsNoTracking()
                    .SingleOrDefaultAsync(payment => payment.IdempotencyKey == key, ct)
                    .WaitAsync(ct);
                if (existing is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return existing.BookingId == body.BookingId
                        ? Results.Json(ToPaymentResponse(existing), JsonOptions, statusCode: 201)
                        : Problem(409, "idempotency_conflict", "This key was used for a different request.");
                }

                await db.Payments
                    .Where(payment => payment.BookingId == body.BookingId
                        && payment.Status == PaymentStatus.Pending
                        && (payment.ProviderSessionId == null || payment.ProviderSessionId == ""))
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(payment => payment.Status, PaymentStatus.Expired)
                            .SetProperty(payment => payment.UpdatedAtUtc, now)
                            .SetProperty(payment => payment.Version, payment => payment.Version + 1),
                        ct)
                    .WaitAsync(ct);

                var active = await db.Payments.AsNoTracking()
                    .AnyAsync(payment => payment.BookingId == body.BookingId
                        && payment.Status != PaymentStatus.Failed
                        && payment.Status != PaymentStatus.Expired
                        && !(payment.Status == PaymentStatus.Pending
                            && (payment.ProviderSessionId == null
                                || payment.ProviderSessionId == "")), ct)
                    .WaitAsync(ct);
                if (active)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "payment_already_exists", "This booking already has a deposit payment.");
                }

                var payment = new Payment
                {
                    Id = ClinicId.New(),
                    BookingId = body.BookingId,
                    PatientId = patientId.Value,
                    Provider = provider.Name,
                    Status = PaymentStatus.Pending,
                    AmountCentavos = deposit.Centavos,
                    Currency = deposit.Currency,
                    IdempotencyKey = key,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now,
                };

                CheckoutSession session;
                try
                {
                    session = await provider.CreateCheckoutSessionAsync(payment, key, ct);
                }
                catch (Exception ex) when (IsProviderFailure(ex))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(
                        503, "payment_provider_unavailable",
                        "The payment provider could not be reached. Try again shortly.");
                }

                payment.ProviderSessionId = session.ProviderSessionId;
                payment.CheckoutUrl = session.CheckoutUrl;
                db.Payments.Add(payment);
                AuditTrail.Add(
                    db, request, user, now, "payment.checkout_created", "Payment", payment.Id, payment.PatientId,
                    new { payment.BookingId });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return Results.Json(ToPaymentResponse(payment), JsonOptions, statusCode: 201);
            }
            catch (DbUpdateException ex)
                when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                if (violation.ConstraintName == "UX_Payments_IdempotencyKey")
                {
                    var seen = await db.Payments.AsNoTracking()
                        .SingleOrDefaultAsync(payment => payment.IdempotencyKey == key, ct)
                        .WaitAsync(ct);
                    if (seen is not null)
                    {
                        return seen.BookingId == body.BookingId
                            ? Results.Json(ToPaymentResponse(seen), JsonOptions, statusCode: 201)
                            : Problem(409, "idempotency_conflict", "This key was used for a different request.");
                    }
                }

                return Problem(409, "payment_already_exists", "This booking already has a deposit payment.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> ConfirmPaymentAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        IPaymentProvider provider,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (!provider.IsConfigured)
            return Problem(503, "payment_provider_unconfigured", "The payment provider is not configured on this service.");

        var payment = await db.Payments.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
            .WaitAsync(ct);
        if (payment is null || (!CanAccessClinicOperations(user) && payment.PatientId != PatientId(user)))
            return Problem(404, "payment_not_found", "No payment with that id.");
        if (IsSettled(payment.Status))
            return Results.Json(ToPaymentResponse(payment), JsonOptions);
        if (payment.Status != PaymentStatus.Pending)
            return Problem(409, "payment_not_confirmable", "This payment can no longer be confirmed.");
        if (string.IsNullOrWhiteSpace(payment.ProviderSessionId))
            return Problem(409, "payment_session_missing", "The payment has no provider checkout session.");

        ProviderSessionState state;
        try
        {
            state = await provider.GetSessionAsync(payment.ProviderSessionId, ct);
        }
        catch (Exception ex) when (IsProviderFailure(ex))
        {
            return Problem(
                503, "payment_provider_unavailable",
                "The payment provider could not be reached. Try again shortly.");
        }

        if (state.Status == PaymentStatus.Pending)
            return Results.Json(ToPaymentResponse(payment), JsonOptions);
        if (state.Status == PaymentStatus.Paid)
        {
            if (state.PaidAmountCentavos is { } paidAmount && paidAmount != payment.AmountCentavos)
                return Problem(409, "payment_amount_mismatch", "The provider reported a different amount.");
            if (string.IsNullOrWhiteSpace(state.ProviderPaymentId))
                return Problem(
                    503, "payment_provider_invalid_response",
                    "The provider did not return a payment reference.");
        }
        else if (state.Status is not (PaymentStatus.Failed or PaymentStatus.Expired))
        {
            return Problem(
                503, "payment_provider_invalid_response", "The provider returned an unknown status.");
        }

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                await PaymentLocks.LockPaymentAsync(db, id, ct);
                var current = await db.Payments
                    .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
                    .WaitAsync(ct);
                if (current is null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(404, "payment_not_found", "No payment with that id.");
                }
                if (IsSettled(current.Status))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Results.Json(ToPaymentResponse(current), JsonOptions);
                }
                if (current.Status != PaymentStatus.Pending)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "payment_not_confirmable", "This payment can no longer be confirmed.");
                }

                var now = clinicTime.UtcNow;
                var next = PaymentStateMachine.Transition(current.Status, state.Status);
                current.Status = next;
                current.UpdatedAtUtc = now;
                current.Version += 1;
                if (next == PaymentStatus.Paid)
                {
                    current.PaidAtUtc = now;
                    current.ProviderPaymentId = state.ProviderPaymentId;
                    db.PaymentLedgerEntries.Add(new PaymentLedgerEntry(
                        ClinicId.New(),
                        current.Id,
                        current.BookingId,
                        current.PatientId,
                        PaymentLedgerEntry.DepositPaidKind,
                        current.AmountCentavos,
                        state.ProviderPaymentId,
                        null,
                        now));
                }

                var action = next == PaymentStatus.Paid
                    ? "payment.paid"
                    : next == PaymentStatus.Failed ? "payment.failed" : "payment.expired";
                AuditTrail.Add(
                    db, request, user, now, action, "Payment", current.Id, current.PatientId,
                    new { current.BookingId });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return Results.Json(ToPaymentResponse(current), JsonOptions);
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "payment_conflict", "The payment changed. Retry the request.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private static async Task<IResult> RefundPaymentAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        IPaymentProvider provider,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var key = request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key))
            return Problem(400, "missing_idempotency_key", "Send an Idempotency-Key header.");
        if (!provider.IsConfigured)
            return Problem(503, "payment_provider_unconfigured", "The payment provider is not configured on this service.");

        PaymentRefundRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<PaymentRefundRequest>(
                request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null || parsed.AmountCentavos <= 0)
            return Problem(400, "invalid_refund_amount", "amountCentavos must be a positive integer.");
        var amountCentavos = parsed.AmountCentavos;

        return await TransactionRetry.RunAsync(async () =>
        {
            await using var transaction = await db.Database
                .BeginTransactionAsync(IsolationLevel.Serializable, ct).WaitAsync(ct);
            try
            {
                await PaymentLocks.LockPaymentAsync(db, id, ct);
                var payment = await db.Payments
                    .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
                    .WaitAsync(ct);
                if (payment is null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(404, "payment_not_found", "No payment with that id.");
                }

                var prior = await db.PaymentLedgerEntries.AsNoTracking()
                    .SingleOrDefaultAsync(entry => entry.IdempotencyKey == key, ct)
                    .WaitAsync(ct);
                if (prior is not null)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return prior.PaymentId == id && prior.Kind == PaymentLedgerEntry.RefundKind
                        ? Results.Json(ToPaymentResponse(payment), JsonOptions)
                        : Problem(409, "idempotency_conflict", "This key was used for a different request.");
                }

                if (payment.Status is not (PaymentStatus.Paid or PaymentStatus.PartiallyRefunded))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "payment_not_refundable", "This payment has no refundable balance.");
                }
                if (amountCentavos > payment.AmountCentavos - payment.RefundedCentavos)
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(
                        400, "invalid_refund_amount",
                        "The refund is larger than the remaining paid amount.");
                }
                if (string.IsNullOrWhiteSpace(payment.ProviderPaymentId))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(409, "payment_not_refundable", "The provider payment reference is missing.");
                }

                ProviderRefund refund;
                try
                {
                    refund = await provider.RefundAsync(
                        payment.ProviderPaymentId, amountCentavos, key, ct);
                }
                catch (Exception ex) when (IsProviderFailure(ex))
                {
                    await transaction.RollbackAsync(ct).WaitAsync(ct);
                    return Problem(
                        503, "payment_provider_unavailable",
                        "The payment provider could not be reached. Try again shortly.");
                }

                var now = clinicTime.UtcNow;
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
                    key,
                    now));
                AuditTrail.Add(
                    db, request, user, now, "payment.refunded", "Payment", payment.Id, payment.PatientId,
                    new
                    {
                        payment.BookingId,
                        amountCentavos,
                        providerRefundId = refund.ProviderRefundId,
                    });

                await db.SaveChangesAsync(ct).WaitAsync(ct);
                await transaction.CommitAsync(ct).WaitAsync(ct);
                return Results.Json(ToPaymentResponse(payment), JsonOptions);
            }
            catch (DbUpdateException ex)
                when (ex.InnerException is PostgresException { SqlState: "23505" } violation)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                db.ChangeTracker.Clear();
                if (violation.ConstraintName == "UX_PaymentLedgerEntries_IdempotencyKey")
                {
                    var prior = await db.PaymentLedgerEntries.AsNoTracking()
                        .SingleOrDefaultAsync(entry => entry.IdempotencyKey == key, ct)
                        .WaitAsync(ct);
                    if (prior is not null && prior.PaymentId == id && prior.Kind == PaymentLedgerEntry.RefundKind)
                    {
                        var current = await db.Payments.AsNoTracking()
                            .SingleAsync(candidate => candidate.Id == id, ct)
                            .WaitAsync(ct);
                        return Results.Json(ToPaymentResponse(current), JsonOptions);
                    }
                }

                return Problem(409, "idempotency_conflict", "This key was used for a different request.");
            }
            catch (DbUpdateConcurrencyException)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(409, "payment_conflict", "The payment changed. Retry the request.");
            }
        }, () => db.ChangeTracker.Clear(), ct);
    }

    private const int MaxWebhookBodyBytes = 1_048_576;

    private static async Task<IResult> ReceivePaymentWebhookAsync(
        string provider,
        HttpRequest request,
        IPaymentProvider paymentProvider,
        IOptions<PaymentsOptions> options,
        PaymentWebhookProcessor processor,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        if (!string.Equals(provider, paymentProvider.Name, StringComparison.OrdinalIgnoreCase))
            return Problem(404, "payment_provider_not_found", "No payment provider with that name.");
        if (options.Value.WebhookPublicKeys.Count == 0)
            return Problem(503, "payment_webhook_unconfigured", "The payment webhook public keys are not configured on this service.");
        if (request.ContentLength is > MaxWebhookBodyBytes)
            return Problem(413, "webhook_too_large", "The webhook body is too large.");

        byte[] rawBody;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxWebhookBodyBytes)
                    return Problem(413, "webhook_too_large", "The webhook body is too large.");
                buffer.Write(chunk, 0, read);
            }
            rawBody = buffer.ToArray();
        }
        catch (IOException)
        {
            return Problem(400, "invalid_webhook_body", "The webhook body could not be read.");
        }

        var signature = request.Headers["X-Maya-Webhook-Signature"].ToString();
        var timestamp = request.Headers["X-Maya-Webhook-Timestamp"].ToString();
        ProviderWebhookEvent webhookEvent;
        try
        {
            webhookEvent = paymentProvider.VerifyWebhook(
                rawBody, signature, timestamp, clinicTime.UtcNowOffset);
        }
        catch (PaymentWebhookException ex)
        {
            var status = ex.Code == "invalid_webhook_signature" ? 401 : 400;
            return Problem(status, ex.Code, ex.Message);
        }

        var payloadHash = Convert.ToHexStringLower(SHA256.HashData(rawBody));
        await processor.IngestAsync(paymentProvider.Name, webhookEvent, payloadHash, request, ct);
        return Results.Ok();
    }

    private static async Task<IResult> ListPaymentWebhookDeadLettersAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.PaymentWebhookEvents.AsNoTracking()
            .Where(record => record.DeadLetteredAtUtc != null);
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var items = await query
            .OrderByDescending(record => record.DeadLetteredAtUtc).ThenBy(record => record.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(record => new PaymentWebhookDeadLetterResponse(
                record.Id,
                record.Provider,
                record.EventId,
                record.EventType,
                record.Livemode,
                record.Attempts,
                record.ReceivedAtUtc,
                record.DeadLetteredAtUtc,
                record.LastError))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(
            new PagedResponse<PaymentWebhookDeadLetterResponse>(items, page, pageSize, total),
            JsonOptions);
    }

    private static async Task<IResult> ListPaymentCancellationIntentsAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.PaymentCancellationIntents.AsNoTracking();
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var items = await query
            .OrderByDescending(intent => intent.CreatedAtUtc).ThenBy(intent => intent.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(intent => new PaymentCancellationIntentResponse(
                intent.Id,
                intent.PaymentId,
                intent.BookingId,
                intent.PatientId,
                intent.CreatedAtUtc,
                intent.UpdatedAtUtc,
                intent.CompletedAtUtc,
                intent.DeadLetteredAtUtc,
                intent.Attempts,
                intent.LastError))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(
            new PagedResponse<PaymentCancellationIntentResponse>(items, page, pageSize, total),
            JsonOptions);
    }

    private static async Task<IResult> ReplayPaymentWebhookDeadLetterAsync(
        Guid id,
        HttpRequest request,
        PaymentWebhookProcessor processor,
        CancellationToken ct) =>
        await processor.ReplayDeadLetterAsync(id, request, ct)
            ? Results.NoContent()
            : Problem(404, "dead_letter_not_found", "No dead letter with that id.");

    private static async Task<IResult> ReplayPaymentCancellationIntentAsync(
        Guid id,
        PaymentCancellationSweep sweep,
        CancellationToken ct) =>
        await sweep.ReplayDeadLetterAsync(id, ct)
            ? Results.NoContent()
            : Problem(404, "dead_letter_not_found", "No dead letter with that id.");

    private static PaymentResponse ToPaymentResponse(Payment payment) =>
        new(
            payment.Id,
            payment.BookingId,
            payment.PatientId,
            payment.Status,
            payment.AmountCentavos,
            payment.Currency,
            payment.RefundedCentavos,
            payment.CheckoutUrl,
            payment.ProviderSessionId,
            payment.CreatedAtUtc,
            payment.PaidAtUtc);

    private static bool IsSettled(string status) =>
        status is PaymentStatus.Paid or PaymentStatus.PartiallyRefunded or PaymentStatus.Refunded;

    private static bool IsProviderFailure(Exception exception) =>
        exception is HttpRequestException
            or TimeoutException
            or Polly.Timeout.TimeoutRejectedException
            or Polly.CircuitBreaker.BrokenCircuitException;
}
