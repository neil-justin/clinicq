using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Payments;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class StripePaymentApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public StripePaymentApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Checkout_Confirm_And_Refund_UseStripeHttpAdapter()
    {
        var handler = new StripeStubHandler();
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "stripe",
            ["Payments:BaseUrl"] = "http://stripe.test/",
            ["Payments:SecretKey"] = "sk_test_dummy",
            ["Payments:WebhookSecret"] = "whsec_test_dummy",
            ["Payments:WebhookLivemode"] = "false",
            ["Payments:SuccessUrl"] = "http://localhost/return",
            ["Payments:CancelUrl"] = "http://localhost/cancel",
            ["Payments:Webhook:Enabled"] = "false",
            ["Payments:Reconciliation:Enabled"] = "false",
            ["Payments:Cancellation:Enabled"] = "false",
        };
        using var host = _factory.CreateHost(
            "Testing",
            settings,
            services =>
            {
                services.AddHttpClient<StripeProvider>(client =>
                    {
                        client.BaseAddress = new Uri("http://stripe.test/");
                        client.DefaultRequestHeaders.Authorization =
                            new AuthenticationHeaderValue("Bearer", "sk_test_dummy");
                    })
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                services.AddScoped<IPaymentProvider>(
                    provider => provider.GetRequiredService<StripeProvider>());
            });

        Guid patientId;
        Guid bookingId;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var doctorId = ClinicId.New();
            patientId = ClinicId.New();
            var slotId = ClinicId.New();
            bookingId = ClinicId.New();
            var now = DateTime.UtcNow;
            var startsAt = now.AddDays(30);
            db.Doctors.Add(new Doctor(doctorId, "Dr Stripe"));
            db.Patients.Add(new Patient(patientId, "Stripe Patient", $"{patientId:N}@example.test"));
            db.Slots.Add(new Slot(slotId, doctorId, startsAt, true));
            db.Bookings.Add(new Booking(bookingId, slotId, patientId, now, startsAt));
            await db.SaveChangesAsync();
        }

        var patient = host.CreateClient().AsPatient(patientId);
        var key = Guid.NewGuid().ToString();
        using (var checkoutRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/payments/checkout")
        {
            Content = JsonContent.Create(new { bookingId }),
        })
        {
            checkoutRequest.Headers.Add("Idempotency-Key", key);
            var created = await patient.SendAsync(checkoutRequest);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
            var paymentId = createdBody.GetProperty("id").GetGuid();
            Assert.Equal("pending", createdBody.GetProperty("status").GetString());
            Assert.Equal("cs_test_api_1", createdBody.GetProperty("providerSessionId").GetString());
            Assert.Equal(
                "https://checkout.stripe.test/cs_test_api_1",
                createdBody.GetProperty("checkoutUrl").GetString());

            var confirmed = await patient.PostAsync($"/v1/payments/{paymentId}/confirm", null);
            Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
            var confirmedBody = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("paid", confirmedBody.GetProperty("status").GetString());

            var staff = host.CreateClient().AsStaff();
            var refundKey = Guid.NewGuid().ToString();
            using var refundRequest = new HttpRequestMessage(
                HttpMethod.Post, $"/v1/payments/{paymentId}/refunds")
            {
                Content = JsonContent.Create(new { amountCentavos = 50000 }),
            };
            refundRequest.Headers.Add("Idempotency-Key", refundKey);
            var refunded = await staff.SendAsync(refundRequest);
            Assert.Equal(HttpStatusCode.OK, refunded.StatusCode);
            var refundedBody = await refunded.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("refunded", refundedBody.GetProperty("status").GetString());

            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var ledger = await db.PaymentLedgerEntries.AsNoTracking()
                .Where(entry => entry.PaymentId == paymentId)
                .OrderBy(entry => entry.OccurredAtUtc)
                .ToListAsync();
            Assert.Equal(
                [PaymentLedgerEntry.DepositPaidKind, PaymentLedgerEntry.RefundKind],
                ledger.Select(entry => entry.Kind).ToArray());
            Assert.Equal([50000L, -50000L], ledger.Select(entry => entry.AmountCentavos).ToArray());

            Assert.Equal(3, handler.Requests.Count);
            var createRequest = handler.Requests[0];
            Assert.Equal("POST", createRequest.Method);
            Assert.Equal("/v1/checkout/sessions", createRequest.Path);
            Assert.Equal("Bearer sk_test_dummy", createRequest.Authorization);
            Assert.Equal(key, createRequest.IdempotencyKey);
            var createForm = ParseForm(createRequest.Body!);
            Assert.Equal("50000", createForm["line_items[0][price_data][unit_amount]"]);
            Assert.Equal("php", createForm["line_items[0][price_data][currency]"]);
            Assert.Equal(bookingId.ToString(), createForm["metadata[bookingId]"]);

            var confirmRequest = handler.Requests[1];
            Assert.Equal("GET", confirmRequest.Method);
            Assert.Equal("/v1/checkout/sessions/cs_test_api_1", confirmRequest.Path);

            var refundRequestRecord = handler.Requests[2];
            Assert.Equal("POST", refundRequestRecord.Method);
            Assert.Equal("/v1/refunds", refundRequestRecord.Path);
            Assert.Equal("Bearer sk_test_dummy", refundRequestRecord.Authorization);
            Assert.Equal(refundKey, refundRequestRecord.IdempotencyKey);
            var refundForm = ParseForm(refundRequestRecord.Body!);
            Assert.Equal("pi_test_api_1", refundForm["payment_intent"]);
            Assert.Equal("50000", refundForm["amount"]);
        }
    }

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

    private sealed class StripeStubHandler : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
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

            var path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/v1/checkout/sessions")
            {
                return Json(
                    """{"id":"cs_test_api_1","url":"https://checkout.stripe.test/cs_test_api_1"}""");
            }
            if (request.Method == HttpMethod.Get && path == "/v1/checkout/sessions/cs_test_api_1")
            {
                return Json(
                    """{"id":"cs_test_api_1","status":"complete","payment_status":"paid","payment_intent":"pi_test_api_1","amount_total":50000}""");
            }
            if (request.Method == HttpMethod.Post && path == "/v1/refunds")
            {
                return Json("""{"id":"re_test_api_1","status":"succeeded"}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(string json) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
    }
}
