using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace ClinicApi.Payments;

/// <summary>
/// Stripe hosted Checkout and refund adapter. The API only sees session and payment
/// references; card and wallet details stay on Stripe's hosted page.
/// </summary>
public sealed class StripeProvider(HttpClient http, IOptions<PaymentsOptions> options) : IPaymentProvider
{
    public const string ProviderName = "stripe";

    private readonly PaymentsOptions _options = options.Value;

    public string Name => ProviderName;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.SecretKey);

    public async Task<CheckoutSession> CreateCheckoutSessionAsync(
        Payment payment,
        string idempotencyKey,
        CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("mode", "payment"),
            new("success_url", ReturnUrl(_options.SuccessUrl, payment.Id)),
            new("cancel_url", ReturnUrl(_options.CancelUrl, payment.Id)),
            new("client_reference_id", payment.Id.ToString()),
            new("line_items[0][price_data][currency]", payment.Currency.ToLowerInvariant()),
            new("line_items[0][price_data][product_data][name]", "Booking deposit"),
            new(
                "line_items[0][price_data][unit_amount]",
                payment.AmountCentavos.ToString(CultureInfo.InvariantCulture)),
            new("line_items[0][quantity]", "1"),
            new("metadata[paymentId]", payment.Id.ToString()),
            new("metadata[bookingId]", payment.BookingId.ToString()),
            new("payment_intent_data[metadata][paymentId]", payment.Id.ToString()),
            new("payment_intent_data[metadata][bookingId]", payment.BookingId.ToString()),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/checkout/sessions")
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Stripe returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        var sessionId = root.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
        var checkoutUrl = root.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(checkoutUrl))
            throw new HttpRequestException("Stripe returned an incomplete checkout session.");

        return new CheckoutSession(sessionId, checkoutUrl);
    }

    public async Task<ProviderSessionState> GetSessionAsync(string sessionId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"v1/checkout/sessions/{Uri.EscapeDataString(sessionId)}");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Stripe returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;
        var status = root.TryGetProperty("status", out var statusElement) ? statusElement.GetString() : null;
        if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase))
            return new ProviderSessionState(PaymentStatus.Expired, null, null);

        var paymentStatus = root.TryGetProperty("payment_status", out var paymentStatusElement)
            ? paymentStatusElement.GetString()
            : null;
        if (string.Equals(paymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            var paymentIntent = root.TryGetProperty("payment_intent", out var intentElement) &&
                intentElement.ValueKind == JsonValueKind.String
                    ? intentElement.GetString()
                    : null;
            long? amount = root.TryGetProperty("amount_total", out var amountElement) &&
                amountElement.ValueKind == JsonValueKind.Number &&
                amountElement.TryGetInt64(out var parsed)
                    ? parsed
                    : null;
            return new ProviderSessionState(PaymentStatus.Paid, paymentIntent, amount);
        }

        return new ProviderSessionState(PaymentStatus.Pending, null, null);
    }

    public async Task<ProviderRefund> RefundAsync(
        string providerPaymentId,
        long amountCentavos,
        string idempotencyKey,
        CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("payment_intent", providerPaymentId),
            new("amount", amountCentavos.ToString(CultureInfo.InvariantCulture)),
            new("reason", "requested_by_customer"),
            new("metadata[refundNote]", "Clinic booking deposit refund"),
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/refunds")
        {
            Content = new FormUrlEncodedContent(form),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Stripe returned HTTP {(int)response.StatusCode}.");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var refundId = document.RootElement.TryGetProperty("id", out var idElement)
            ? idElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(refundId))
            throw new HttpRequestException("Stripe returned an incomplete refund.");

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

        if (!string.Equals(payments.Provider, StripeProvider.ProviderName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported Payments:Provider '{payments.Provider}'. Use 'fake' or 'stripe'.");
        }

        ValidateReturnUrl(payments.SuccessUrl, "Payments:SuccessUrl", environment);
        ValidateReturnUrl(payments.CancelUrl, "Payments:CancelUrl", environment);

        var resilience = configuration.GetSection("Resilience").Get<ResilienceOptions>()
            ?? new ResilienceOptions();

        services.AddHttpClient<StripeProvider>((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<PaymentsOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl);
                if (!string.IsNullOrWhiteSpace(options.SecretKey))
                    client.DefaultRequestHeaders.Authorization =
                        new AuthenticationHeaderValue("Bearer", options.SecretKey);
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
            provider.GetRequiredService<StripeProvider>());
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
                $"{key} must be an absolute http or https URL when Payments:Provider is stripe.");
        }

        var productionLike = environment is not null &&
            (environment.IsProduction() || environment.IsEnvironment("Staging"));
        if (productionLike && uri.IsLoopback)
        {
            throw new InvalidOperationException(
                $"{key} must not point to localhost in {environment!.EnvironmentName} when Payments:Provider is stripe.");
        }
    }
}
