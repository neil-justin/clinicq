using System.Collections.Concurrent;
using ClinicApi.Domain;
using Microsoft.Extensions.Options;

namespace ClinicApi.Payments;

/// <summary>In-memory provider for local development and CI; no network or card data.</summary>
public sealed class FakePaymentProvider(IOptions<PaymentsOptions> options) : IPaymentProvider
{
    public const string ProviderName = "fake";

    private sealed record SessionState(string Status, string? PaymentId, long AmountCentavos);

    private readonly PaymentsOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, SessionState> _sessions = new();
    private readonly ConcurrentDictionary<string, CheckoutSession> _checkoutByIdempotencyKey = new();
    private readonly ConcurrentDictionary<string, string> _refundsByIdempotencyKey = new();
    private readonly ConcurrentQueue<ProviderRequest> _requests = new();
    private TaskCompletionSource? _getSessionGate;
    private int _getSessionGateRemaining;
    private TaskCompletionSource? _refundGate;
    private int _refundGateRemaining;
    private Exception? _nextFailure;

    public string Name => ProviderName;

    public bool IsConfigured => true;

    public IReadOnlyList<ProviderRequest> Requests => _requests.ToArray();

    public void FailNext(Exception exception) => Interlocked.Exchange(ref _nextFailure, exception);

    public void HoldNextGetSession(int callers)
    {
        _getSessionGateRemaining = Math.Max(1, callers);
        Volatile.Write(
            ref _getSessionGate,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public void HoldNextRefund(int callers)
    {
        _refundGateRemaining = Math.Max(1, callers);
        Volatile.Write(
            ref _refundGate,
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    public void MarkPaid(string sessionId, string providerPaymentId, long? amountCentavos = null)
    {
        var current = _sessions[sessionId];
        _sessions[sessionId] = current with
        {
            Status = PaymentStatus.Paid,
            PaymentId = providerPaymentId,
            AmountCentavos = amountCentavos ?? current.AmountCentavos,
        };
    }

    public void MarkFailed(string sessionId)
    {
        var current = _sessions[sessionId];
        _sessions[sessionId] = current with { Status = PaymentStatus.Failed };
    }

    public void MarkExpired(string sessionId)
    {
        var current = _sessions[sessionId];
        _sessions[sessionId] = current with { Status = PaymentStatus.Expired };
    }

    public Task<CheckoutSession> CreateCheckoutSessionAsync(
        Payment payment,
        string idempotencyKey,
        CancellationToken ct)
    {
        ThrowIfFailureRequested();
        _requests.Enqueue(new ProviderRequest("create", idempotencyKey));

        if (_checkoutByIdempotencyKey.TryGetValue(idempotencyKey, out var existing))
            return Task.FromResult(existing);

        var sessionId = $"cs_fake_{ClinicId.New():N}";
        var session = new CheckoutSession(sessionId, $"https://checkout.fake.test/{sessionId}");
        _sessions[sessionId] = new SessionState(
            PaymentStatus.Pending, null, payment.AmountCentavos);
        _checkoutByIdempotencyKey[idempotencyKey] = session;
        return Task.FromResult(session);
    }

    public async Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        ThrowIfFailureRequested();
        _requests.Enqueue(new ProviderRequest("confirm", null));

        var gate = Volatile.Read(ref _getSessionGate);
        if (gate is not null)
        {
            if (Interlocked.Decrement(ref _getSessionGateRemaining) <= 0)
            {
                Interlocked.CompareExchange(ref _getSessionGate, null, gate);
                gate.TrySetResult();
            }
            await gate.Task.WaitAsync(ct);
        }

        if (!_sessions.TryGetValue(sessionId, out var session))
            throw new HttpRequestException("Fake checkout session not found.");
        if (_options.FakeAutoConfirm && session.Status == PaymentStatus.Pending)
        {
            session = session with
            {
                Status = PaymentStatus.Paid,
                PaymentId = $"pay_fake_{sessionId}",
            };
            _sessions[sessionId] = session;
        }

        return new ProviderSessionState(
            session.Status, session.PaymentId, session.AmountCentavos);
    }

    public async Task<ProviderRefund> RefundAsync(
        string providerPaymentId,
        long amountCentavos,
        string idempotencyKey,
        CancellationToken ct)
    {
        ThrowIfFailureRequested();
        _requests.Enqueue(new ProviderRequest("refund", idempotencyKey));

        var gate = Volatile.Read(ref _refundGate);
        if (gate is not null)
        {
            if (Interlocked.Decrement(ref _refundGateRemaining) <= 0)
            {
                Interlocked.CompareExchange(ref _refundGate, null, gate);
                gate.TrySetResult();
            }
            await gate.Task.WaitAsync(ct);
        }

        var refundId = _refundsByIdempotencyKey.GetOrAdd(
            idempotencyKey, _ => $"re_fake_{ClinicId.New():N}");
        return new ProviderRefund(refundId);
    }

    public ProviderWebhookEvent VerifyWebhook(
        byte[] rawBody,
        string signatureHeader,
        DateTimeOffset nowUtc) =>
        PaymentWebhookVerifier.VerifyAndParse(rawBody, signatureHeader, _options, nowUtc);

    public string CreateWebhookSignatureHeader(
        byte[] rawBody,
        DateTimeOffset timestamp,
        string? secret = null,
        bool livemode = false) =>
        PaymentWebhookSignature.Header(
            secret ?? _options.WebhookSecret,
            timestamp.ToUnixTimeSeconds(),
            rawBody,
            livemode);

    private void ThrowIfFailureRequested()
    {
        if (Interlocked.Exchange(ref _nextFailure, null) is { } failure)
            throw failure;
    }
}

public sealed record ProviderRequest(string Operation, string? IdempotencyKey);
