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

        Assert.Equal("cs_test_1", session.ProviderSessionId);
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
    public async Task CreateSession_PutsPerSessionPaymentIdInReturnUrls()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(CheckoutResponse()));
        using var services = BuildProvider(handler, maxRetryAttempts: 1);
        var payment = NewPayment();

        await CreateSessionAsync(services, payment);

        using var document = JsonDocument.Parse(handler.Bodies.Single());
        var attributes = document.RootElement
            .GetProperty("data")
            .GetProperty("attributes");
        Assert.Equal(
            $"http://localhost/return?paymentId={payment.Id}",
            attributes.GetProperty("success_url").GetString());
        Assert.Equal(
            $"http://localhost/cancel?paymentId={payment.Id}",
            attributes.GetProperty("cancel_url").GetString());
    }

    [Fact]
    public void PaymentConfiguration_RejectsRelativeReturnUrlForPayMongo()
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
        services.AddHttpClient<PayMongoProvider>()
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        return services.BuildServiceProvider();
    }

    private static IConfiguration Configuration(IReadOnlyDictionary<string, string?>? overrides = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "paymongo",
            ["Payments:BaseUrl"] = "http://paymongo.test/",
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

    private static HttpResponseMessage CheckoutResponse() =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {"data":{"id":"cs_test_1","attributes":{"checkout_url":"https://checkout.test/cs_test_1"}}}
                """,
                Encoding.UTF8,
                "application/json"),
        };

    private sealed class StubHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Content is not null)
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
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
