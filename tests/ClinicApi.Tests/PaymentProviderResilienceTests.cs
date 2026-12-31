using System.Net;
using System.Text;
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

        Assert.Equal("cs_test_1", session.ProviderSessionId);
        Assert.Equal("https://checkout.stripe.test/cs_test_1", session.CheckoutUrl);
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
    public async Task CreateSession_SendsStripeFormAndHeadersWithReturnPaymentIds()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(CheckoutResponse()));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        var payment = NewPayment();

        await CreateSessionAsync(services, payment);

        var request = handler.Requests.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/v1/checkout/sessions", request.Path);
        Assert.Equal("Bearer sk_test_dummy", request.Authorization);
        Assert.Equal("checkout-key", request.IdempotencyKey);
        var form = ParseForm(request.Body!);
        Assert.Equal("payment", form["mode"]);
        Assert.Equal($"http://localhost/return?paymentId={payment.Id}", form["success_url"]);
        Assert.Equal($"http://localhost/cancel?paymentId={payment.Id}", form["cancel_url"]);
        Assert.Equal("50000", form["line_items[0][price_data][unit_amount]"]);
        Assert.Equal("php", form["line_items[0][price_data][currency]"]);
        Assert.Equal("Booking deposit", form["line_items[0][price_data][product_data][name]"]);
        Assert.Equal(payment.Id.ToString(), form["metadata[paymentId]"]);
        Assert.Equal(payment.BookingId.ToString(), form["metadata[bookingId]"]);
    }

    [Fact]
    public async Task GetSession_ParsesPaidExpiredAndPendingStates()
    {
        var handler = new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/cs_test_paid", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(
                    """{"id":"cs_test_paid","status":"complete","payment_status":"paid","payment_intent":"pi_test_1","amount_total":50000}"""));
            if (path.EndsWith("/cs_test_expired", StringComparison.Ordinal))
                return Task.FromResult(JsonResponse(
                    """{"id":"cs_test_expired","status":"expired","payment_status":"unpaid"}"""));
            return Task.FromResult(JsonResponse(
                """{"id":"cs_test_open","status":"open","payment_status":"unpaid"}"""));
        });
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();

        var paid = await provider.GetSessionAsync("cs_test_paid", CancellationToken.None);
        var expired = await provider.GetSessionAsync("cs_test_expired", CancellationToken.None);
        var pending = await provider.GetSessionAsync("cs_test_open", CancellationToken.None);

        Assert.Equal(PaymentStatus.Paid, paid.Status);
        Assert.Equal("pi_test_1", paid.ProviderPaymentId);
        Assert.Equal(50000, paid.PaidAmountCentavos);
        Assert.Equal(PaymentStatus.Expired, expired.Status);
        Assert.Equal(PaymentStatus.Pending, pending.Status);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("GET", request.Method);
            Assert.Equal("Bearer sk_test_dummy", request.Authorization);
        });
    }

    [Fact]
    public async Task Refund_SendsPaymentIntentAmountAndIdempotencyKey()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(JsonResponse(
            """{"id":"re_test_1","status":"succeeded"}""")));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IPaymentProvider>();

        var refund = await provider.RefundAsync("pi_test_1", 10000, "refund-key", CancellationToken.None);

        Assert.Equal("re_test_1", refund.ProviderRefundId);
        var request = handler.Requests.Single();
        Assert.Equal("POST", request.Method);
        Assert.Equal("/v1/refunds", request.Path);
        Assert.Equal("Bearer sk_test_dummy", request.Authorization);
        Assert.Equal("refund-key", request.IdempotencyKey);
        var form = ParseForm(request.Body!);
        Assert.Equal("pi_test_1", form["payment_intent"]);
        Assert.Equal("10000", form["amount"]);
    }

    [Fact]
    public void PaymentConfiguration_RejectsRelativeReturnUrlForStripe()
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

        Assert.Contains("Use 'fake' or 'stripe'", exception.Message);
    }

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
        services.AddHttpClient<StripeProvider>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Configuration(IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "stripe",
            ["Payments:BaseUrl"] = "http://stripe.test/",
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
        """{"id":"cs_test_1","url":"https://checkout.stripe.test/cs_test_1"}""");

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(
                pair => Decode(pair[0]),
                pair => pair.Length > 1 ? Decode(pair[1]) : "");

    private static string Decode(string value) =>
        Uri.UnescapeDataString(value.Replace('+', ' '));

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
