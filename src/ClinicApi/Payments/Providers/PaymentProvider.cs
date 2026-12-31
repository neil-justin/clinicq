using ClinicApi.Domain;

namespace ClinicApi.Payments;

public sealed class PaymentsOptions
{
    public string Provider { get; set; } = "fake";
    public bool FakeAutoConfirm { get; set; }
    public string BaseUrl { get; set; } = "https://api.paymongo.com/";
    public string SecretKey { get; set; } = "";
    public long DepositCentavos { get; set; } = 50000;
    public string Currency { get; set; } = Money.Php;
    public string SuccessUrl { get; set; } = "http://localhost:4200/checkout/return";
    public string CancelUrl { get; set; } = "http://localhost:4200/appointments";
    public int AttemptTimeoutMs { get; set; } = 3000;
    public int TotalTimeoutMs { get; set; } = 6000;
    public int MaxRetryAttempts { get; set; } = 1;
    public string WebhookSecret { get; set; } = "";
    public string WebhookPreviousSecret { get; set; } = "";
    public string? WebhookPreviousSecretExpiresAtUtc { get; set; }
    public bool WebhookLivemode { get; set; }
    public int WebhookTimestampToleranceSeconds { get; set; } = 300;
    public PaymentWebhookOptions Webhook { get; set; } = new();
    public PaymentReconciliationOptions Reconciliation { get; set; } = new();
    public PaymentConfirmationOptions Confirmation { get; set; } = new();
}

public sealed class PaymentWebhookOptions
{
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 5;
    public int MaxAttempts { get; set; } = 5;
    public int BackoffSeconds { get; set; } = 2;
    public int LeaseSeconds { get; set; } = 30;
    public int BatchSize { get; set; } = 20;
}

public sealed class PaymentReconciliationOptions
{
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 30;
    public int BatchSize { get; set; } = 20;
    public int WindowHours { get; set; } = 24;
}

public sealed class PaymentConfirmationOptions
{
    public int BatchSize { get; set; } = 20;
    public int LeaseSeconds { get; set; } = 30;
    public int BaseBackoffSeconds { get; set; } = 30;
    public int MaxBackoffSeconds { get; set; } = 300;
    public int StaleSessionMinutes { get; set; } = 60;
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

    ProviderWebhookEvent VerifyWebhook(
        byte[] rawBody,
        string signatureHeader,
        DateTimeOffset nowUtc);
}
