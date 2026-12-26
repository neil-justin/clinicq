using System.Collections.Concurrent;
using ClinicApi.Domain;

namespace ClinicApi.Payments;

/// <summary>In-memory provider for local development and CI; no network or card data.</summary>
public sealed class FakePaymentProvider : IPaymentProvider
{
    public const string ProviderName = "fake";

    private sealed record SessionState(string Status, string? PaymentId, long AmountCentavos);

    private readonly ConcurrentDictionary<string, SessionState> _sessions = new();
    private readonly ConcurrentDictionary<string, CheckoutSession> _checkoutByIdempotencyKey = new();
    private readonly ConcurrentDictionary<string, string> _refundsByIdempotencyKey = new();
    private readonly ConcurrentQueue<ProviderRequest> _requests = new();
    private Exception? _nextFailure;

    public string Name => ProviderName;

    public bool IsConfigured => true;

    public IReadOnlyList<ProviderRequest> Requests => _requests.ToArray();

    public void FailNext(Exception exception) => Interlocked.Exchange(ref _nextFailure, exception);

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

    public Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        ThrowIfFailureRequested();
        _requests.Enqueue(new ProviderRequest("confirm", null));

        if (!_sessions.TryGetValue(sessionId, out var session))
            throw new HttpRequestException("Fake checkout session not found.");

        return Task.FromResult(new ProviderSessionState(
            session.Status, session.PaymentId, session.AmountCentavos));
    }

    public Task<ProviderRefund> RefundAsync(
        string providerPaymentId,
        long amountCentavos,
        string idempotencyKey,
        CancellationToken ct)
    {
        ThrowIfFailureRequested();
        _requests.Enqueue(new ProviderRequest("refund", idempotencyKey));

        var refundId = _refundsByIdempotencyKey.GetOrAdd(
            idempotencyKey, _ => $"re_fake_{ClinicId.New():N}");
        return Task.FromResult(new ProviderRefund(refundId));
    }

    private void ThrowIfFailureRequested()
    {
        if (Interlocked.Exchange(ref _nextFailure, null) is { } failure)
            throw failure;
    }
}

public sealed record ProviderRequest(string Operation, string? IdempotencyKey);
