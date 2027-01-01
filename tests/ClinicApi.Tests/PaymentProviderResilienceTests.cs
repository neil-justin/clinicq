using System.Net;
using System.Text;
using System.Text.Json;
using ClinicApi.Domain;
using ClinicApi.Payments;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace ClinicApi.Tests;

public class PaymentProviderResilienceTests
{
    [Fact]
    public async Task CreateSession_RetriesTransientFailuresThenSucceeds()
    {
        var calls = 0;
        var handler = new StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(calls < 3
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : CheckoutResponse());
        });
        using var services = BuildProvider(handler, maxRetryAttempts: 2);

        var session = await CreateSessionAsync(services);

        Assert.Equal("checkout_test_1", session.ProviderSessionId);
        Assert.Equal(
            "https://payments-web-sandbox.paymaya.com/v2/checkout?id=checkout_test_1",
            session.CheckoutUrl);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task CreateSession_StopsAfterBoundedRetries()
    {
        var handler = new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);

        await Assert.ThrowsAsync<HttpRequestException>(() => CreateSessionAsync(services));

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CreateSession_AttemptTimeoutCancelsSlowProvider()
    {
        var handler = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return CheckoutResponse();
        });
        using var services = BuildProvider(handler, maxRetryAttempts: 1);

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => CreateSessionAsync(services));

        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task CreateSession_CircuitBreakerOpensAfterRepeatedFailures()
    {
        var handler = new StubHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var services = BuildProvider(
            handler, maxRetryAttempts: 1, circuitBreakerMinimumThroughput: 2, circuitBreakerFailureRatio: 0.5);

        await Assert.ThrowsAsync<HttpRequestException>(() => CreateSessionAsync(services));
        var callsBeforeOpen = handler.Calls;

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => CreateSessionAsync(services));

        Assert.IsAssignableFrom<BrokenCircuitException>(exception);
        Assert.Equal(callsBeforeOpen, handler.Calls);
    }

    [Fact]
    public async Task CreateSession_SendsMayaCheckoutJsonAndPublicKeyAuth()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(CheckoutResponse()));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        var payment = NewPayment();

        await CreateSessionAsync(services, payment);

        var request = handler.Requests.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/checkout/v1/checkouts", request.Path);
        Assert.Equal(Basic("pk_test_dummy"), request.Authorization);
        Assert.Equal("checkout-key", request.IdempotencyKey);
        using var document = JsonDocument.Parse(request.Body!);
        var root = document.RootElement;
        Assert.Equal(500m, root.GetProperty("totalAmount").GetProperty("value").GetDecimal());
        Assert.Equal("PHP", root.GetProperty("totalAmount").GetProperty("currency").GetString());
        Assert.Equal(payment.Id.ToString("N"), root.GetProperty("requestReferenceNumber").GetString());
        var redirects = root.GetProperty("redirectUrl");
        Assert.Equal(
            $"http://localhost/return?paymentId={payment.Id}",
            redirects.GetProperty("success").GetString());
        Assert.Equal(
            $"http://localhost/cancel?paymentId={payment.Id}",
            redirects.GetProperty("failure").GetString());
        Assert.Equal(
            $"http://localhost/cancel?paymentId={payment.Id}",
            redirects.GetProperty("cancel").GetString());
    }

    [Fact]
    public async Task GetSession_ParsesPaidExpiredAndPendingStates()
    {
        var handler = new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/pay_test_paid", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(
                    """{"id":"pay_test_paid","isPaid":true,"status":"PAYMENT_SUCCESS","amount":"500.00","currency":"PHP"}"""));
            if (path.EndsWith("/pay_test_expired", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(
                    """{"id":"pay_test_expired","isPaid":false,"status":"PAYMENT_EXPIRED","amount":"500.00","currency":"PHP"}"""));
            return Task.FromResult(JsonResponse(
                """{"id":"pay_test_open","isPaid":false,"status":"PENDING_PAYMENT","amount":"500.00","currency":"PHP"}"""));
        });
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();

        var paid = await provider.GetSessionAsync("pay_test_paid", CancellationToken.None);
        var expired = await provider.GetSessionAsync("pay_test_expired", CancellationToken.None);
        var pending = await provider.GetSessionAsync("pay_test_open", CancellationToken.None);

        Assert.Equal(PaymentStatus.Paid, paid.Status);
        Assert.Equal("pay_test_paid", paid.ProviderPaymentId);
        Assert.Equal(50000, paid.PaidAmountCentavos);
        Assert.Equal(PaymentStatus.Expired, expired.Status);
        Assert.Equal(PaymentStatus.Pending, pending.Status);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("GET", request.Method);
            Assert.StartsWith("/payments/v1/payments/", request.Path);
            Assert.Equal(Basic("sk_test_dummy"), request.Authorization);
        });
    }

    [Fact]
    public async Task Refund_SendsAmountAndIdempotencyKeyWithSecretKeyAuth()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(JsonResponse(
            """{"refundId":"refund_test_1","status":"SUCCESS"}""")));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();

        var refund = await provider.RefundAsync("pay_test_1", 10000, "refund-key", CancellationToken.None);

        Assert.Equal("refund_test_1", refund.ProviderRefundId);
        var request = handler.Requests.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/checkout/v1/checkouts/pay_test_1/refunds", request.Path);
        Assert.Equal(Basic("sk_test_dummy"), request.Authorization);
        Assert.Equal("refund-key", request.IdempotencyKey);
        using var document = JsonDocument.Parse(request.Body!);
        var root = document.RootElement;
        Assert.Equal(100m, root.GetProperty("amount").GetProperty("value").GetDecimal());
        Assert.Equal("PHP", root.GetProperty("amount").GetProperty("currency").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("reason").GetString()));
    }

    [Fact]
    public void PaymentConfiguration_RejectsRelativeReturnUrlForMaya()
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["Payments:SuccessUrl"] = "payments/return",
        });

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddClinicPayments(configuration));
    }

    [Fact]
    public void PaymentConfiguration_RejectsLocalhostReturnUrlInProduction()
    {
        var configuration = Configuration();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddClinicPayments(configuration, new StubEnvironment("Production")));

        Assert.Contains("must not point to localhost", exception.Message);
    }

    [Fact]
    public void PaymentConfiguration_AllowsLocalhostReturnUrlInDevelopment()
    {
        var configuration = Configuration();

        new ServiceCollection().AddClinicPayments(configuration, new StubEnvironment("Development"));
    }

    [Fact]
    public void PaymentConfiguration_RejectsUnsupportedProvider()
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "unknown",
        });

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddClinicPayments(configuration));

        Assert.Contains("Use 'fake' or 'maya'", exception.Message);
    }

    private static string Basic(string key) =>
        $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:"))}";

    private static async Task<CheckoutSession> CreateSessionAsync(
        IServiceProvider services,
        Payment? payment = null)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();
        return await provider.CreateCheckoutSessionAsync(
            payment ?? NewPayment(),
            "checkout-key",
            CancellationToken.None);
    }

    private static Payment NewPayment() =>
        new()
        {
            Id = Guid.NewGuid(),
            BookingId = Guid.NewGuid(),
            PatientId = Guid.NewGuid(),
            AmountCentavos = 50000,
            Currency = "PHP",
            IdempotencyKey = "checkout-key",
        };

    private static ServiceProvider BuildProvider(
        StubHandler handler,
        int maxRetryAttempts,
        int circuitBreakerMinimumThroughput = 100,
        double circuitBreakerFailureRatio = 0.5)
    {
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["Payments:MaxRetryAttempts"] = maxRetryAttempts.ToString(),
            ["Resilience:CircuitBreakerFailureRatio"] = circuitBreakerFailureRatio.ToString(),
            ["Resilience:CircuitBreakerMinimumThroughput"] = circuitBreakerMinimumThroughput.ToString(),
        });
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddClinicPayments(configuration);
        services.AddHttpClient<MayaProvider>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Configuration(IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "maya",
            ["Payments:BaseUrl"] = "http://maya.test/",
            ["Payments:PublicKey"] = "pk_test_dummy",
            ["Payments:SecretKey"] = "sk_test_dummy",
            ["Payments:SuccessUrl"] = "http://localhost/return",
            ["Payments:CancelUrl"] = "http://localhost/cancel",
            ["Payments:AttemptTimeoutMs"] = "200",
            ["Payments:TotalTimeoutMs"] = "5000",
            ["Payments:MaxRetryAttempts"] = "1",
            ["Resilience:RetryDelayMs"] = "10",
            ["Resilience:CircuitBreakerFailureRatio"] = "0.5",
            ["Resilience:CircuitBreakerMinimumThroughput"] = "100",
            ["Resilience:CircuitBreakerSamplingMs"] = "1000",
            ["Resilience:CircuitBreakerBreakMs"] = "500",
        };
        if (overrides is not null)
        {
            foreach (var pair in overrides)
                values[pair.Key] = pair.Value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static HttpResponseMessage CheckoutResponse() => JsonResponse(
        """{"checkoutId":"checkout_test_1","redirectUrl":"https://payments-web-sandbox.paymaya.com/v2/checkout?id=checkout_test_1"}""");

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed record CapturedRequest(
        string Method,
        string Path,
        string? Authorization,
        string? IdempotencyKey,
        string? Body);

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            var body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new CapturedRequest(
                request.Method.Method,
                request.RequestUri!.AbsolutePath,
                request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out var keys)
                    ? keys.SingleOrDefault()
                    : request.Headers.TryGetValues("X-Idempotency-Key", out var mayaKeys)
                        ? mayaKeys.SingleOrDefault()
                        : null,
                body));
            return await handler(request, cancellationToken);
        }
    }

    private sealed class StubEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "ClinicApi.Tests";

        public string ContentRootPath { get; set; } = "";

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
