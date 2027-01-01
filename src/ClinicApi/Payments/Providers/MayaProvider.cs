using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace ClinicApi.Payments;

/// <summary>
/// Maya Checkout hosted checkout and refund adapter. The API only sees checkout and payment
/// references; card and wallet details stay on Maya's hosted page.
/// </summary>
public sealed class MayaProvider(HttpClient http, IOptions<PaymentsOptions> options) : IPaymentProvider
{
    public const string ProviderName = "maya";

    private readonly PaymentsOptions _options = options.Value;

    public string Name => ProviderName;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.PublicKey) &&
        !string.IsNullOrWhiteSpace(_options.SecretKey);

    public async Task<CheckoutSession> CreateCheckoutSessionAsync(
        Payment payment,
        string idempotencyKey,
        CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["totalAmount"] = new JsonObject
            {
                ["value"] = payment.AmountCentavos / 100m,
                ["currency"] = payment.Currency,
            },
            ["redirectUrl"] = new JsonObject
            {
                ["success"] = ReturnUrl(_options.SuccessUrl, payment.Id),
                ["failure"] = ReturnUrl(_options.CancelUrl, payment.Id),
                ["cancel"] = ReturnUrl(_options.CancelUrl, payment.Id),
            },
            ["requestReferenceNumber"] = payment.Id.ToString("N"),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "checkout/v1/checkouts")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = Basic(_options.PublicKey);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Maya returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        var sessionId = root.TryGetProperty("checkoutId", out var idElement) ? idElement.GetString() : null;
        var checkoutUrl = root.TryGetProperty("redirectUrl", out var urlElement)
            ? urlElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(checkoutUrl))
            throw new HttpRequestException("Maya returned an incomplete checkout session.");

        return new CheckoutSession(sessionId, checkoutUrl);
    }

    public async Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"payments/v1/payments/{Uri.EscapeDataString(sessionId)}");
        request.Headers.Authorization = Basic(_options.SecretKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Maya returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            if (root.GetArrayLength() == 0)
                return new ProviderSessionState(PaymentStatus.Pending, null, null);
            root = root[0];
        }

        var status = root.TryGetProperty("status", out var statusElement)
            ? statusElement.GetString()
            : null;
        if (string.Equals(status, "PAYMENT_SUCCESS", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "CAPTURED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(status, "REFUNDED", StringComparison.OrdinalIgnoreCase))
        {
            var paymentId = root.TryGetProperty("id", out var idElement)
                ? idElement.GetString()
                : sessionId;
            return new ProviderSessionState(
                PaymentStatus.Paid,
                paymentId,
                TryParseAmountCentavos(root, "amount"));
        }

        if (string.Equals(status, "PAYMENT_EXPIRED", StringComparison.OrdinalIgnoreCase))
            return new ProviderSessionState(PaymentStatus.Expired, null, null);

        if (status is "PAYMENT_FAILED" or "PAYMENT_CANCELLED" or "VOIDED" or "ACCOUNT_ABUSE" or "PAYMENT_INVALID")
            return new ProviderSessionState(PaymentStatus.Failed, null, null);

        return new ProviderSessionState(PaymentStatus.Pending, null, null);
    }

    public async Task<ProviderRefund> RefundAsync(
        string providerPaymentId,
        long amountCentavos,
        string idempotencyKey,
        CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["amount"] = new JsonObject
            {
                ["value"] = amountCentavos / 100m,
                ["currency"] = _options.Currency,
            },
            ["reason"] = "Clinic booking deposit refund",
        };

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"checkout/v1/checkouts/{Uri.EscapeDataString(providerPaymentId)}/refunds")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = Basic(_options.SecretKey);
        request.Headers.Add("X-Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Maya returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        var refundId = root.TryGetProperty("refundId", out var refundElement)
            ? refundElement.GetString()
            : root.TryGetProperty("id", out var idElement)
                ? idElement.GetString()
                : null;
        if (string.IsNullOrWhiteSpace(refundId))
            throw new HttpRequestException("Maya returned an incomplete refund.");
        if (root.TryGetProperty("status", out var statusElement) &&
            string.Equals(statusElement.GetString(), "FAILED", StringComparison.OrdinalIgnoreCase))
        {
            throw new HttpRequestException("Maya rejected the refund.");
        }

        return new ProviderRefund(refundId);
    }

    public ProviderWebhookEvent VerifyWebhook(
        byte[] rawBody,
        string signatureHeader,
        string timestampHeader,
        DateTimeOffset nowUtc) =>
        PaymentWebhookVerifier.VerifyAndParse(
            rawBody, signatureHeader, timestampHeader, _options, nowUtc);

    private static AuthenticationHeaderValue Basic(string key) =>
        new(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:")));

    private static string ReturnUrl(string configuredUrl, Guid paymentId)
    {
        var builder = new UriBuilder(configuredUrl);
        var query = builder.Query.TrimStart('?');
        var payment = $"paymentId={paymentId}";
        builder.Query = string.IsNullOrEmpty(query) ? payment : $"{query}&{payment}";
        return builder.Uri.ToString();
    }

    private static long? TryParseAmountCentavos(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var element))
            return null;
        decimal value;
        if (element.ValueKind == JsonValueKind.Number)
        {
            if (!element.TryGetDecimal(out value))
                return null;
        }
        else if (element.ValueKind == JsonValueKind.String)
        {
            if (!decimal.TryParse(
                    element.GetString(),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture,
                    out value))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        return decimal.ToInt64(decimal.Round(value * 100m, 0, MidpointRounding.AwayFromZero));
    }
}

public static class PaymentsRegistration
{
    public static IServiceCollection AddClinicPayments(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        var section = configuration.GetSection("Payments");
        services.Configure<PaymentsOptions>(section);
        var payments = section.Get<PaymentsOptions>() ?? new PaymentsOptions();

        if (string.Equals(payments.Provider, FakePaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<FakePaymentProvider>();
            services.AddSingleton<IPaymentProvider>(provider =>
                provider.GetRequiredService<FakePaymentProvider>());
            return services;
        }

        if (!string.Equals(payments.Provider, MayaProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported Payments:Provider '{payments.Provider}'. Use 'fake' or 'maya'.");
        }

        ValidateReturnUrl(payments.SuccessUrl, "Payments:SuccessUrl", environment);
        ValidateReturnUrl(payments.CancelUrl, "Payments:CancelUrl", environment);

        var resilience = configuration.GetSection("Resilience").Get<ResilienceOptions>()
            ?? new ResilienceOptions();

        services.AddHttpClient<MayaProvider>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl);
            })
            .AddStandardResilienceHandler(standard =>
            {
                standard.AttemptTimeout.Timeout = TimeSpan.FromMilliseconds(payments.AttemptTimeoutMs);
                standard.TotalRequestTimeout.Timeout = TimeSpan.FromMilliseconds(payments.TotalTimeoutMs);
                standard.Retry.MaxRetryAttempts = payments.MaxRetryAttempts;
                standard.Retry.Delay = TimeSpan.FromMilliseconds(resilience.RetryDelayMs);
                standard.Retry.BackoffType = DelayBackoffType.Exponential;
                standard.Retry.UseJitter = true;
                standard.CircuitBreaker.FailureRatio = resilience.CircuitBreakerFailureRatio;
                standard.CircuitBreaker.MinimumThroughput = resilience.CircuitBreakerMinimumThroughput;
                standard.CircuitBreaker.SamplingDuration = TimeSpan.FromMilliseconds(
                    Math.Max(resilience.CircuitBreakerSamplingMs, payments.AttemptTimeoutMs * 2));
                standard.CircuitBreaker.BreakDuration =
                    TimeSpan.FromMilliseconds(resilience.CircuitBreakerBreakMs);
            });

        services.AddScoped<IPaymentProvider>(provider =>
            provider.GetRequiredService<MayaProvider>());
        return services;
    }

    private static void ValidateReturnUrl(
        string value,
        string key,
        IHostEnvironment? environment)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException(
                $"{key} must be an absolute http or https URL when Payments:Provider is maya.");
        }

        var productionLike = environment is not null &&
            (environment.IsProduction() || environment.IsEnvironment("Staging"));
        if (productionLike && uri.IsLoopback)
        {
            throw new InvalidOperationException(
                $"{key} must not point to localhost in {environment!.EnvironmentName} when Payments:Provider is maya.");
        }
    }
}
