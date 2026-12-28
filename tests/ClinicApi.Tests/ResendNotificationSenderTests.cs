using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClinicApi.Waitlist;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClinicApi.Tests;

public sealed class ResendNotificationSenderTests
{
    [Fact]
    public async Task SendAccountAsync_PostsResendPayloadWithBearerKeyAndComposedMessage()
    {
        var handler = new CaptureHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.resend.com/") };
        var sender = new ResendNotificationSender(http, Configuration(), NullLogger<ResendNotificationSender>.Instance);
        var notification = new AccountNotification(
            Guid.NewGuid(),
            "patient@example.test",
            "Test Patient",
            "verify_email",
            "https://clinic.example/verify-email?token=test-link-token");

        await sender.SendAccountAsync(notification, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request?.Method);
        Assert.Equal(new Uri("https://api.resend.com/emails"), handler.Request?.RequestUri);
        Assert.Equal("Bearer", handler.Request?.Headers.Authorization?.Scheme);
        Assert.Equal("re_test_key", handler.Request?.Headers.Authorization?.Parameter);
        using var document = JsonDocument.Parse(handler.RequestBody!);
        var payload = document.RootElement;
        Assert.Equal("Clinic <onboarding@resend.dev>", payload.GetProperty("from").GetString());
        Assert.Equal("patient@example.test", payload.GetProperty("to")[0].GetString());
        Assert.Equal("Verify your clinic account", payload.GetProperty("subject").GetString());
        Assert.Contains("https://clinic.example/verify-email?token=test-link-token", payload.GetProperty("text").GetString());
    }

    [Fact]
    public async Task SendAsync_NonSuccessResponseThrowsWithoutRecipientOrLink()
    {
        var handler = new CaptureHandler(HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.resend.com/") };
        var sender = new ResendNotificationSender(http, Configuration(), NullLogger<ResendNotificationSender>.Instance);
        var notification = new WaitlistNotification(
            Guid.NewGuid(),
            "private@example.test",
            "Private Patient",
            "Dr Test",
            DateTime.UtcNow.AddDays(1));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => sender.SendAsync(notification, CancellationToken.None));

        Assert.Contains("HTTP 500", exception.Message);
        Assert.DoesNotContain("private@example.test", exception.Message);
        Assert.DoesNotContain("Private Patient", exception.Message);
    }

    [Fact]
    public async Task SendAsync_MissingApiKeyThrowsWithoutCallingHttp()
    {
        var handler = new CaptureHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.resend.com/") };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Email:FromAddress"] = "onboarding@resend.dev",
        }).Build();
        var sender = new ResendNotificationSender(http, configuration, NullLogger<ResendNotificationSender>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendAccountAsync(
            new AccountNotification(Guid.NewGuid(), "patient@example.test", "Patient", "verify_email", "https://clinic.example"),
            CancellationToken.None));

        Assert.Contains("ResendApiKey", exception.Message);
        Assert.Null(handler.Request);
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Email:ResendApiKey"] = "re_test_key",
            ["Notifications:Email:FromAddress"] = "onboarding@resend.dev",
            ["Notifications:Email:FromName"] = "Clinic",
        }).Build();

    private sealed class CaptureHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent("{\"id\":\"email_test\"}", Encoding.UTF8, "application/json"),
            };
        }
    }
}
