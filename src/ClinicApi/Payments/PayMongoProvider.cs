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
/// PayMongo hosted checkout and refund adapter. The API only sees session and payment
/// references; card and wallet details stay on PayMongo's hosted page.
/// </summary>
public sealed class PayMongoProvider(HttpClient http, IOptions<PaymentsOptions> options) : IPaymentProvider
{
    public const string ProviderName = "paymongo";

    private readonly PaymentsOptions _options = options.Value;

    public string Name => ProviderName;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.SecretKey);

    public async Task<CheckoutSession> CreateCheckoutSessionAsync(
        Payment payment,
        string idempotencyKey,
        CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["attributes"] = new JsonObject
                {
                    ["description"] = "Booking deposit",
                    ["line_items"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "Booking deposit",
                        ["amount"] = payment.AmountCentavos,
                        ["currency"] = payment.Currency,
                        ["quantity"] = 1,
                    }),
                    ["payment_method_types"] = new JsonArray("card", "gcash", "qrph"),
                    ["success_url"] = ReturnUrl(_options.SuccessUrl, payment.Id),
                    ["cancel_url"] = ReturnUrl(_options.CancelUrl, payment.Id),
                    ["reference_number"] = payment.Id.ToString("N"),
                    ["metadata"] = new JsonObject
                    {
                        ["paymentId"] = payment.Id.ToString(),
                        ["bookingId"] = payment.BookingId.ToString(),
                    },
                    ["send_email_receipt"] = false,
                    ["show_description"] = true,
                    ["show_line_items"] = true,
                },
            },
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v2/checkout_sessions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"PayMongo returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var data = document.RootElement.GetProperty("data");
        var sessionId = data.GetProperty("id").GetString();
        var checkoutUrl = data.GetProperty("attributes").GetProperty("checkout_url").GetString();
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(checkoutUrl))
            throw new HttpRequestException("PayMongo returned an incomplete checkout session.");

        return new CheckoutSession(sessionId, checkoutUrl);
    }

    public async Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"v1/checkout_sessions/{Uri.EscapeDataString(sessionId)}");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"PayMongo returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var attributes = document.RootElement.GetProperty("data").GetProperty("attributes");
        if (attributes.TryGetProperty("status", out var status) &&
            string.Equals(status.GetString(), "expired", StringComparison.OrdinalIgnoreCase))
        {
            return new ProviderSessionState(PaymentStatus.Expired, null, null);
        }

        if (attributes.TryGetProperty("payments", out var payments) &&
            payments.ValueKind == JsonValueKind.Array)
        {
            foreach (var payment in payments.EnumerateArray())
            {
                if (!payment.TryGetProperty("attributes", out var paymentAttributes) ||
                    !paymentAttributes.TryGetProperty("status", out var paymentStatus) ||
                    !string.Equals(paymentStatus.GetString(), "paid", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var paymentId = payment.TryGetProperty("id", out var id) ? id.GetString() : null;
                long? amount = paymentAttributes.TryGetProperty("amount", out var amountElement) &&
                    amountElement.TryGetInt64(out var parsed)
                        ? parsed
                        : null;
                return new ProviderSessionState(PaymentStatus.Paid, paymentId, amount);
            }
        }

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
            ["data"] = new JsonObject
            {
                ["attributes"] = new JsonObject
                {
                    ["amount"] = amountCentavos,
                    ["payment_id"] = providerPaymentId,
                    ["reason"] = "others",
                    ["notes"] = "Clinic booking deposit refund",
                },
            },
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/refunds")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"PayMongo returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var refundId = document.RootElement.GetProperty("data").GetProperty("id").GetString();
        if (string.IsNullOrWhiteSpace(refundId))
            throw new HttpRequestException("PayMongo returned an incomplete refund.");

        return new ProviderRefund(refundId);
    }

    public ProviderWebhookEvent VerifyWebhook(
        byte[] rawBody,
        string signatureHeader,
        DateTimeOffset nowUtc) =>
        PaymentWebhookVerifier.VerifyAndParse(rawBody, signatureHeader, _options, nowUtc);

    private static string ReturnUrl(string configuredUrl, Guid paymentId)
    {
        var builder = new UriBuilder(configuredUrl);
        var query = builder.Query.TrimStart('?');
        var payment = $"paymentId={paymentId}";
        builder.Query = string.IsNullOrEmpty(query) ? payment : $"{query}&{payment}";
        return builder.Uri.ToString();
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
        PaymentWebhookVerifier.ParsePreviousExpiry(payments);

        if (string.Equals(payments.Provider, FakePaymentProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<FakePaymentProvider>();
            services.AddSingleton<IPaymentProvider>(provider =>
                provider.GetRequiredService<FakePaymentProvider>());
            return services;
        }

        if (!string.Equals(payments.Provider, PayMongoProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported Payments:Provider '{payments.Provider}'. Use 'fake' or 'paymongo'.");
        }

        ValidateReturnUrl(payments.SuccessUrl, "Payments:SuccessUrl", environment);
        ValidateReturnUrl(payments.CancelUrl, "Payments:CancelUrl", environment);

        var resilience = configuration.GetSection("Resilience").Get<ResilienceOptions>()
            ?? new ResilienceOptions();

        services.AddHttpClient<PayMongoProvider>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl);
                if (!string.IsNullOrWhiteSpace(options.SecretKey))
                {
                    var credentials = Convert.ToBase64String(
                        Encoding.UTF8.GetBytes($"{options.SecretKey}:"));
                    client.DefaultRequestHeaders.Authorization =
                        new AuthenticationHeaderValue("Basic", credentials);
                }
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
            provider.GetRequiredService<PayMongoProvider>());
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
                $"{key} must be an absolute http or https URL when Payments:Provider is paymongo.");
        }

        var productionLike = environment is not null &&
            (environment.IsProduction() || environment.IsEnvironment("Staging"));
        if (productionLike && uri.IsLoopback)
        {
            throw new InvalidOperationException(
                $"{key} must not point to localhost in {environment!.EnvironmentName} when Payments:Provider is paymongo.");
        }
    }
}
