using ClinicApi.Domain;

namespace ClinicApi.Payments;

public sealed class PaymentsOptions
{
    public string Provider { get; set; } = "fake";
    public string BaseUrl { get; set; } = "https://api.paymongo.com/";
    public string SecretKey { get; set; } = "";
    public long DepositCentavos { get; set; } = 50000;
    public string Currency { get; set; } = Money.Php;
    public string SuccessUrl { get; set; } = "http://localhost:4200/payments/return";
    public string CancelUrl { get; set; } = "http://localhost:4200/payments/cancel";
    public int AttemptTimeoutMs { get; set; } = 3000;
    public int TotalTimeoutMs { get; set; } = 6000;
    public int MaxRetryAttempts { get; set; } = 1;
}

public sealed record CheckoutSession(string ProviderSessionId, string CheckoutUrl);

public sealed record ProviderSessionState(
    string Status,
    string? ProviderPaymentId,
    long? PaidAmountCentavos);

public sealed record ProviderRefund(string ProviderRefundId);

public interface IPaymentProvider
{
    string Name { get; }

    bool IsConfigured { get; }

    Task<CheckoutSession> CreateCheckoutSessionAsync(
        Payment payment,
        string idempotencyKey,
        CancellationToken ct);

    Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct);

    Task<ProviderRefund> RefundAsync(
        string providerPaymentId,
        long amountCentavos,
        string idempotencyKey,
        CancellationToken ct);
}
