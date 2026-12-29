using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace ClinicApi.Waitlist;

/// <summary>Sends waitlist and account email through the Mailjet Send API v3.1 without logging addresses or links.</summary>
public sealed class MailjetNotificationSender(
    HttpClient http,
    IConfiguration configuration,
    ILogger<MailjetNotificationSender> logger) : INotificationSender
{
    // Mailjet field names are PascalCase; JsonContent.Create defaults to camelCase.
    private static readonly JsonSerializerOptions PayloadJson = new() { PropertyNamingPolicy = null };

    public async Task SendAsync(WaitlistNotification notification, CancellationToken ct)
    {
        var body = $"{notification.DoctorName} has an appointment slot at "
            + $"{notification.SlotStartsAtUtc:yyyy-MM-dd HH:mm} UTC.";
        await SendAsync(notification.Email, notification.PatientName, "Clinic slot available", body, ct);
    }

    public async Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
    {
        var (subject, body) = notification.Compose();
        await SendAsync(notification.Email, notification.DisplayName, subject, body, ct);
    }

    private async Task SendAsync(string to, string displayName, string subject, string body, CancellationToken ct)
    {
        var apiKey = configuration["Notifications:Email:MailjetApiKey"];
        var secretKey = configuration["Notifications:Email:MailjetSecretKey"];
        if (string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(secretKey))
            throw new InvalidOperationException("Notifications:Email:MailjetApiKey and MailjetSecretKey are not configured.");
        var fromAddress = configuration["Notifications:Email:FromAddress"];
        if (string.IsNullOrWhiteSpace(fromAddress))
            throw new InvalidOperationException("Notifications:Email:FromAddress is not configured.");
        var fromName = configuration["Notifications:Email:FromName"] ?? "Clinicq";

        using var request = new HttpRequestMessage(HttpMethod.Post, "v3.1/send");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{apiKey}:{secretKey}")));
        // codeql[cs/sensitive-data-transmission] verification and reset links are intentionally sent to the account email
        request.Content = JsonContent.Create(new
        {
            Messages = new[]
            {
                new
                {
                    From = new { Email = fromAddress, Name = fromName },
                    To = new[] { new { Email = to, Name = displayName } },
                    Subject = subject,
                    TextPart = body,
                },
            },
        }, options: PayloadJson);

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning(
                "Email delivery failed through Mailjet; HTTP {StatusCode}.",
                (int)response.StatusCode);
            throw new HttpRequestException(
                $"Email provider request failed with HTTP {(int)response.StatusCode}.");
        }

        var accepted = await MessageAcceptedAsync(response, ct);
        if (!accepted)
        {
            logger.LogWarning("Email delivery failed through Mailjet; provider status was not success.");
            throw new HttpRequestException("Email provider did not accept the message.");
        }
    }

    private static async Task<bool> MessageAcceptedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!document.RootElement.TryGetProperty("Messages", out var messages) ||
                messages.ValueKind != JsonValueKind.Array ||
                messages.GetArrayLength() == 0)
                return false;
            var status = messages[0].TryGetProperty("Status", out var value) ? value.GetString() : null;
            return string.Equals(status, "success", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
