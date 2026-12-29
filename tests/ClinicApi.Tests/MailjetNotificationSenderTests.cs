using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClinicApi.Waitlist;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace ClinicApi.Tests;

public sealed class MailjetNotificationSenderTests
{
    private const string SuccessBody =
        "{\"Messages\":[{\"Status\":\"success\",\"To\":[{\"Email\":\"patient@example.test\"}]}]}";

    [Fact]
    public async Task SendAsync_PostsWaitlistMailjetPayloadWithBasicAuth()
    {
        var handler = new CaptureHandler(HttpStatusCode.OK, SuccessBody);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(http, Configuration(), new ListLogger<MailjetNotificationSender>());
        var notification = new WaitlistNotification(
            Guid.NewGuid(),
            "patient@example.test",
            "Test Patient",
            "Dr Test",
            new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        await sender.SendAsync(notification, CancellationToken.None);

        Assert.Equal(HttpMethod.Post, handler.Request?.Method);
        Assert.Equal(new Uri("https://api.mailjet.com/v3.1/send"), handler.Request?.RequestUri);
        Assert.Equal("Basic", handler.Request?.Headers.Authorization?.Scheme);
        Assert.Equal(
            Convert.ToBase64String(Encoding.UTF8.GetBytes("mj_key:mj_secret")),
            handler.Request?.Headers.Authorization?.Parameter);

        using var document = JsonDocument.Parse(handler.RequestBody!);
        var message = document.RootElement.GetProperty("Messages")[0];
        Assert.Equal("sender@example.test", message.GetProperty("From").GetProperty("Email").GetString());
        Assert.Equal("Clinicq", message.GetProperty("From").GetProperty("Name").GetString());
        Assert.Equal("patient@example.test", message.GetProperty("To")[0].GetProperty("Email").GetString());
        Assert.Equal("Test Patient", message.GetProperty("To")[0].GetProperty("Name").GetString());
        Assert.Equal("Clinic slot available", message.GetProperty("Subject").GetString());
        var body = message.GetProperty("TextPart").GetString();
        Assert.Contains("Dr Test", body);
        Assert.Contains("2030-01-02 03:04 UTC", body);
    }

    [Theory]
    [InlineData("verify_email", "Verify your clinic account")]
    [InlineData("reset_password", "Reset your clinic password")]
    public async Task SendAccountAsync_UsesComposedSubjectAndBody(string purpose, string expectedSubject)
    {
        var handler = new CaptureHandler(HttpStatusCode.OK, SuccessBody);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(http, Configuration(), new ListLogger<MailjetNotificationSender>());
        var notification = new AccountNotification(
            Guid.NewGuid(),
            "patient@example.test",
            "Test Patient",
            purpose,
            "https://clinic.example/account?token=test-link-token");

        await sender.SendAccountAsync(notification, CancellationToken.None);

        using var document = JsonDocument.Parse(handler.RequestBody!);
        var message = document.RootElement.GetProperty("Messages")[0];
        Assert.Equal("patient@example.test", message.GetProperty("To")[0].GetProperty("Email").GetString());
        Assert.Equal(expectedSubject, message.GetProperty("Subject").GetString());
        Assert.Contains(
            "https://clinic.example/account?token=test-link-token",
            message.GetProperty("TextPart").GetString());
    }

    [Fact]
    public async Task SendAsync_NonSuccessResponseThrowsWithoutRecipientOrLink()
    {
        var handler = new CaptureHandler(HttpStatusCode.InternalServerError, "{}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(http, Configuration(), new ListLogger<MailjetNotificationSender>());
        var notification = new AccountNotification(
            Guid.NewGuid(),
            "private@example.test",
            "Private Patient",
            "verify_email",
            "https://clinic.example/verify-email?token=secret-link-token");

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => sender.SendAccountAsync(notification, CancellationToken.None));

        Assert.Contains("HTTP 500", exception.Message);
        Assert.DoesNotContain("private@example.test", exception.Message);
        Assert.DoesNotContain("Private Patient", exception.Message);
        Assert.DoesNotContain("secret-link-token", exception.Message);
    }

    [Fact]
    public async Task SendAsync_ProviderStatusFailureThrowsGenericError()
    {
        var handler = new CaptureHandler(
            HttpStatusCode.OK,
            "{\"Messages\":[{\"Status\":\"error\",\"Errors\":[{\"ErrorCode\":\"MJ01\"}]}]}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(http, Configuration(), new ListLogger<MailjetNotificationSender>());
        var notification = new WaitlistNotification(
            Guid.NewGuid(),
            "private@example.test",
            "Private Patient",
            "Dr Test",
            DateTime.UtcNow.AddDays(1));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => sender.SendAsync(notification, CancellationToken.None));

        Assert.Contains("did not accept the message", exception.Message);
        Assert.DoesNotContain("private@example.test", exception.Message);
        Assert.DoesNotContain("Private Patient", exception.Message);
    }

    [Theory]
    [InlineData("Notifications:Email:MailjetApiKey", "MailjetApiKey")]
    [InlineData("Notifications:Email:MailjetSecretKey", "MailjetSecretKey")]
    [InlineData("Notifications:Email:FromAddress", "FromAddress")]
    public async Task SendAsync_MissingConfigurationThrowsWithoutCallingHttp(
        string missingKey, string expectedMessageFragment)
    {
        var values = new Dictionary<string, string?>
        {
            ["Notifications:Email:MailjetApiKey"] = "mj_key",
            ["Notifications:Email:MailjetSecretKey"] = "mj_secret",
            ["Notifications:Email:FromAddress"] = "sender@example.test",
        };
        values.Remove(missingKey);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var handler = new CaptureHandler(HttpStatusCode.OK, SuccessBody);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(
            http, configuration, new ListLogger<MailjetNotificationSender>());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendAccountAsync(
            new AccountNotification(
                Guid.NewGuid(), "patient@example.test", "Patient", "verify_email", "https://clinic.example"),
            CancellationToken.None));

        Assert.Contains(expectedMessageFragment, exception.Message);
        Assert.Null(handler.Request);
    }

    [Fact]
    public async Task SendAsync_FailureLogsContainNoRecipientNameOrLink()
    {
        var logger = new ListLogger<MailjetNotificationSender>();
        var handler = new CaptureHandler(
            HttpStatusCode.OK,
            "{\"Messages\":[{\"Status\":\"error\"}]}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.mailjet.com/") };
        var sender = new MailjetNotificationSender(http, Configuration(), logger);
        var notification = new AccountNotification(
            Guid.NewGuid(),
            "private@example.test",
            "Private Patient",
            "reset_password",
            "https://clinic.example/reset-password?token=secret-link-token");

        await Assert.ThrowsAsync<HttpRequestException>(
            () => sender.SendAccountAsync(notification, CancellationToken.None));

        var logs = string.Join("\n", logger.Messages);
        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain("private@example.test", logs);
        Assert.DoesNotContain("Private Patient", logs);
        Assert.DoesNotContain("secret-link-token", logs);
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Notifications:Email:MailjetApiKey"] = "mj_key",
            ["Notifications:Email:MailjetSecretKey"] = "mj_secret",
            ["Notifications:Email:FromAddress"] = "sender@example.test",
            ["Notifications:Email:FromName"] = "Clinicq",
        }).Build();

    private sealed class CaptureHandler(HttpStatusCode status, string responseBody) : HttpMessageHandler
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
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
