using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace ClinicApi.IntegrationTests;

public class OpenApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public OpenApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Document_DescribesEveryV1RouteAndTheBookingContract()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/v1/slots", out _));
        Assert.True(paths.TryGetProperty("/v1/bookings", out var bookings));
        Assert.True(paths.TryGetProperty("/v1/bookings/{id}", out var bookingById));
        var bookingPatch = bookingById.GetProperty("patch");
        Assert.True(bookingPatch.GetProperty("responses").TryGetProperty("412", out _));
        Assert.Contains(
            bookingPatch.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "If-Match");

        var bookingPost = bookings.GetProperty("post");
        var responses = bookingPost.GetProperty("responses");
        Assert.True(responses.TryGetProperty("201", out _));
        Assert.True(responses.TryGetProperty("409", out _));
        Assert.True(responses.TryGetProperty("429", out _));
        Assert.True(bookingPost.TryGetProperty("security", out _));
        Assert.Contains(
            bookingPost.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");

        var components = document.GetProperty("components");
        var bearer = components.GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());

        var schemas = components.GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("BookingRequest", out var request));
        Assert.True(request.GetProperty("properties").TryGetProperty("slotId", out _));

        Assert.True(paths.TryGetProperty("/v1/payments/checkout", out var paymentCheckout));
        var checkoutPost = paymentCheckout.GetProperty("post");
        Assert.True(checkoutPost.TryGetProperty("security", out _));
        Assert.Contains(
            checkoutPost.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.True(paths.TryGetProperty("/v1/payments/{id}/refunds", out var paymentRefunds));
        Assert.Contains(
            paymentRefunds.GetProperty("post").GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.True(paths.TryGetProperty("/v1/payments/webhooks/{provider}", out var paymentWebhook));
        Assert.False(paymentWebhook.GetProperty("post").TryGetProperty("security", out _));
        Assert.True(paths.TryGetProperty(
            "/v1/payments/webhooks/dead-letters/{id}/replay", out var paymentDeadLetterReplay));
        Assert.True(paymentDeadLetterReplay.GetProperty("post").TryGetProperty("security", out _));
        Assert.True(paths.TryGetProperty(
            "/v1/payments/cancellation-intents/{id}/replay", out var cancellationReplay));
        Assert.True(cancellationReplay.GetProperty("post").TryGetProperty("security", out _));
    }

    [Fact]
    public async Task Document_DescribesDiscoveryListAndStaffRoutesAndScopes()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var paths = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paths");
        foreach (var path in new[]
                 {
                     "/v1/doctors",
                     "/v1/services",
                     "/v1/patients/me",
                     "/v1/bookings",
                     "/v1/waitlist",
                     "/v1/payments",
                     "/v1/staff/slots",
                     "/v1/bookings/archive/jobs",
                     "/v1/outbox/dead-letters",
                     "/v1/payments/webhooks/dead-letters",
                     "/v1/payments/cancellation-intents",
                 })
        {
            Assert.True(paths.TryGetProperty(path, out var route), $"missing {path}");
            Assert.True(route.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _), $"missing 200 for {path}");
        }

        Assert.False(paths.GetProperty("/v1/doctors").GetProperty("get").TryGetProperty("security", out _));
        Assert.False(paths.GetProperty("/v1/services").GetProperty("get").TryGetProperty("security", out _));
        foreach (var path in new[]
                 {
                     "/v1/patients/me",
                     "/v1/bookings",
                     "/v1/waitlist",
                     "/v1/payments",
                     "/v1/staff/slots",
                     "/v1/bookings/archive/jobs",
                     "/v1/outbox/dead-letters",
                     "/v1/payments/webhooks/dead-letters",
                     "/v1/payments/cancellation-intents",
                 })
        {
            Assert.True(paths.GetProperty(path).GetProperty("get").TryGetProperty("security", out _), $"missing security for {path}");
        }

        Assert.True(paths.TryGetProperty("/v1/slots/{id}", out var slotById));
        var deleteSlot = slotById.GetProperty("delete");
        Assert.True(deleteSlot.TryGetProperty("security", out _));
        Assert.True(deleteSlot.GetProperty("responses").TryGetProperty("409", out _));
    }

    [Fact]
    public async Task Document_DescribesAccountLifecycleRoutesAndAnonymousEndpoints()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var paths = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("paths");
        var expected = new Dictionary<string, string>
        {
            ["/v1/auth/signup"] = "202",
            ["/v1/auth/verify-email"] = "204",
            ["/v1/auth/resend-verification"] = "202",
            ["/v1/auth/forgot-password"] = "202",
            ["/v1/auth/reset-password"] = "204",
        };
        foreach (var (path, successStatus) in expected)
        {
            Assert.True(paths.TryGetProperty(path, out var route), $"missing {path}");
            var post = route.GetProperty("post");
            Assert.True(post.GetProperty("responses").TryGetProperty(successStatus, out _), $"missing {successStatus} for {path}");
            Assert.False(post.TryGetProperty("security", out _), $"unexpected security for {path}");
        }
        Assert.True(paths.GetProperty("/v1/auth/signup").GetProperty("post")
            .GetProperty("responses").TryGetProperty("409", out _));
        Assert.True(paths.GetProperty("/v1/auth/verify-email").GetProperty("post")
            .GetProperty("responses").TryGetProperty("400", out _));
    }

    [Fact]
    public async Task Document_DescribesGoogleSignInRouteAndRequest()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/v1/auth/google", out var googleRoute));
        var post = googleRoute.GetProperty("post");
        foreach (var status in new[] { "200", "400", "401", "409", "429", "503" })
            Assert.True(post.GetProperty("responses").TryGetProperty(status, out _), $"missing {status}");
        Assert.False(post.TryGetProperty("security", out _));
        var schema = document.GetProperty("components").GetProperty("schemas").GetProperty("GoogleSignInRequest");
        Assert.True(schema.GetProperty("properties").TryGetProperty("idToken", out _));
    }

    [Fact]
    public async Task Document_DescribesRefreshRouteAndTokenResponse()
    {
        var client = _factory.CreateClient("Development");

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/v1/auth/refresh", out var refreshRoute));
        var refreshPost = refreshRoute.GetProperty("post");
        Assert.True(refreshPost.GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(refreshPost.GetProperty("responses").TryGetProperty("401", out _));
        Assert.False(refreshPost.TryGetProperty("security", out _));
        var tokenResponse = document.GetProperty("components").GetProperty("schemas").GetProperty("TokenResponse");
        var properties = tokenResponse.GetProperty("properties");
        Assert.True(properties.TryGetProperty("refreshToken", out _));
        Assert.True(properties.TryGetProperty("refreshTokenExpiresAtUtc", out _));
    }
}
