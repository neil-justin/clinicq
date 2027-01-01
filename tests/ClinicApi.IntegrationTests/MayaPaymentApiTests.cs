using System.Net;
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

public class MayaPaymentApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public MayaPaymentApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Checkout_Confirm_And_Refund_UseMayaHttpAdapter()
    {
        var handler = new MayaStubHandler();
        var settings = new Dictionary<string, string?>
        {
            ["Payments:Provider"] = "maya",
            ["Payments:BaseUrl"] = "http://maya.test/",
            ["Payments:PublicKey"] = "pk_test_dummy",
            ["Payments:SecretKey"] = "sk_test_dummy",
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
                services.AddHttpClient<MayaProvider>(client =>
                        client.BaseAddress = new Uri("http://maya.test/"))
                    .ConfigurePrimaryHttpMessageHandler(() => handler);
                services.AddScoped<IPaymentProvider>(
                    provider => provider.GetRequiredService<MayaProvider>());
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
            db.Doctors.Add(new Doctor(doctorId, "Dr Maya"));
            db.Patients.Add(new Patient(patientId, "Maya Patient", $"{patientId:N}@example.test"));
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
            Assert.Equal("pay_test_api_1", createdBody.GetProperty("providerSessionId").GetString());
            Assert.Equal(
                "https://payments-web-sandbox.paymaya.com/v2/checkout?id=pay_test_api_1",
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
            Assert.Equal("/checkout/v1/checkouts", createRequest.Path);
            Assert.Equal(Basic("pk_test_dummy"), createRequest.Authorization);
            Assert.Equal(key, createRequest.IdempotencyKey);
            using (var document = JsonDocument.Parse(createRequest.Body!))
            {
                var root = document.RootElement;
                Assert.Equal(500m, root.GetProperty("totalAmount").GetProperty("value").GetDecimal());
                Assert.Equal("PHP", root.GetProperty("totalAmount").GetProperty("currency").GetString());
                Assert.Contains(
                    $"paymentId={paymentId}",
                    root.GetProperty("redirectUrl").GetProperty("success").GetString());
            }

            var confirmRequest = handler.Requests[1];
            Assert.Equal("GET", confirmRequest.Method);
            Assert.Equal("/payments/v1/payments/pay_test_api_1", confirmRequest.Path);
            Assert.Equal(Basic("sk_test_dummy"), confirmRequest.Authorization);

            var refundRecord = handler.Requests[2];
            Assert.Equal("POST", refundRecord.Method);
            Assert.Equal("/checkout/v1/checkouts/pay_test_api_1/refunds", refundRecord.Path);
            Assert.Equal(Basic("sk_test_dummy"), refundRecord.Authorization);
            Assert.Equal(refundKey, refundRecord.IdempotencyKey);
            using (var document = JsonDocument.Parse(refundRecord.Body!))
            {
                var root = document.RootElement;
                Assert.Equal(500m, root.GetProperty("amount").GetProperty("value").GetDecimal());
                Assert.Equal("PHP", root.GetProperty("amount").GetProperty("currency").GetString());
            }
        }
    }

    private static string Basic(string key) =>
        $"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key}:"))}";

    private sealed record CapturedRequest(
        string Method,
        string Path,
        string? Authorization,
        string? IdempotencyKey,
        string? Body);

    private sealed class MayaStubHandler : HttpMessageHandler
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
                    : request.Headers.TryGetValues("X-Idempotency-Key", out var mayaKeys)
                        ? mayaKeys.SingleOrDefault()
                        : null,
                body));

            var path = request.RequestUri.AbsolutePath;
            if (request.Method == HttpMethod.Post && path == "/checkout/v1/checkouts")
            {
                return Json(
                    """{"checkoutId":"pay_test_api_1","redirectUrl":"https://payments-web-sandbox.paymaya.com/v2/checkout?id=pay_test_api_1"}""");
            }
            if (request.Method == HttpMethod.Get && path == "/payments/v1/payments/pay_test_api_1")
            {
                return Json(
                    """{"id":"pay_test_api_1","isPaid":true,"status":"PAYMENT_SUCCESS","amount":"500.00","currency":"PHP"}""");
            }
            if (request.Method == HttpMethod.Post &&
                path == "/checkout/v1/checkouts/pay_test_api_1/refunds")
            {
                return Json("""{"refundId":"refund_test_api_1","status":"SUCCESS"}""");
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
