using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace ClinicApi.Waitlist;

/// <summary>Sends waitlist and account email through the Resend HTTP API; avoids SMTP ports blocked on free hosts.</summary>
public sealed class ResendNotificationSender(
    HttpClient http,
    IConfiguration configuration,
    ILogger<ResendNotificationSender> logger) : INotificationSender
{
    public async Task SendAsync(WaitlistNotification notification, CancellationToken ct)
    {
        var body = $"{notification.DoctorName} has an appointment slot at "
            + $"{notification.SlotStartsAtUtc:yyyy-MM-dd HH:mm} UTC.";
        await SendAsync(notification.Email, "Clinic slot available", body, ct);
    }

    public async Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
    {
        var (subject, body) = notification.Compose();
        await SendAsync(notification.Email, subject, body, ct);
    }

    private async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        var apiKey = configuration["Notifications:Email:ResendApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Notifications:Email:ResendApiKey is not configured.");
        var fromAddress = configuration["Notifications:Email:FromAddress"]
            ?? throw new InvalidOperationException("Notifications:Email:FromAddress is not configured.");
        var fromName = configuration["Notifications:Email:FromName"] ?? "Clinic";
        var from = string.IsNullOrWhiteSpace(fromName) ? fromAddress : $"{fromName} <{fromAddress}>";

        using var request = new HttpRequestMessage(HttpMethod.Post, "emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        // codeql[cs/sensitive-data-transmission] the verification or reset link is intentionally sent to the address being verified
        request.Content = JsonContent.Create(new
        {
            from,
            to = new[] { to },
            subject,
            text = body,
        });

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning(
                "Email delivery failed through the configured HTTP provider; HTTP {StatusCode}.",
                (int)response.StatusCode);
            throw new HttpRequestException(
                $"Email provider request failed with HTTP {(int)response.StatusCode}.");
        }
    }
}
