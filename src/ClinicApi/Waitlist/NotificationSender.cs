using System.Net;
using System.Net.Mail;

namespace ClinicApi.Waitlist;

public sealed record WaitlistNotification(
    Guid PatientId,
    string Email,
    string PatientName,
    string DoctorName,
    DateTime SlotStartsAtUtc);

public sealed record AccountNotification(
    Guid UserId,
    string Email,
    string DisplayName,
    string Purpose,
    string Link);

public interface INotificationSender
{
    Task SendAsync(WaitlistNotification notification, CancellationToken ct);

    Task SendAccountAsync(AccountNotification notification, CancellationToken ct);
}

/// <summary>Default free-path sender: records the notification as a structured log instead of email.</summary>
public sealed class LogNotificationSender(ILogger<LogNotificationSender> logger) : INotificationSender
{
    public Task SendAsync(WaitlistNotification notification, CancellationToken ct)
    {
        // logs keep identifiers, not the patient's name or email; the outbox row carries the delivery fields
        logger.LogInformation(
            "Waitlist notification for {PatientId}: {DoctorName} has a slot at {SlotStartsAtUtc:O}",
            notification.PatientId,
            notification.DoctorName,
            notification.SlotStartsAtUtc);
        return Task.CompletedTask;
    }

    public Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
    {
        logger.LogInformation("Account notification queued.");
        return Task.CompletedTask;
    }
}

/// <summary>Sends waitlist and account emails through a configured SMTP relay without logging addresses or links.</summary>
public sealed class SmtpNotificationSender(
    IConfiguration configuration,
    ILogger<SmtpNotificationSender> logger) : INotificationSender
{
    public async Task SendAsync(WaitlistNotification notification, CancellationToken ct)
    {
        var body = $"{notification.DoctorName} has an appointment slot at "
            + $"{notification.SlotStartsAtUtc:yyyy-MM-dd HH:mm} UTC.";
        await SendAsync(notification.Email, notification.PatientName, "Clinic slot available", body, ct);
    }

    public async Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
    {
        var (subject, body) = notification.Purpose switch
        {
            "verify_email" => (
                "Verify your clinic account",
                $"Use this link to verify your email address:\n\n{notification.Link}\n\n"
                + "If you did not create an account, ignore this message."),
            "reset_password" => (
                "Reset your clinic password",
                $"Use this link to reset your password:\n\n{notification.Link}\n\n"
                + "If you did not request a reset, ignore this message."),
            _ => ("Clinic account notice", notification.Link),
        };
        await SendAsync(notification.Email, notification.DisplayName, subject, body, ct);
    }

    private async Task SendAsync(string to, string displayName, string subject, string body, CancellationToken ct)
    {
        var host = configuration["Notifications:Email:Host"]
            ?? throw new InvalidOperationException("Notifications:Email:Host is not configured.");
        var fromAddress = configuration["Notifications:Email:FromAddress"]
            ?? throw new InvalidOperationException("Notifications:Email:FromAddress is not configured.");
        var fromName = configuration["Notifications:Email:FromName"] ?? "Clinic";
        var port = Math.Max(1, configuration.GetValue("Notifications:Email:Port", 587));
        var timeoutMs = Math.Max(1000, configuration.GetValue("Notifications:Email:TimeoutMs", 10000));

        using var message = new MailMessage
        {
            From = new MailAddress(fromAddress, fromName),
            Subject = subject,
            // codeql[cs/sensitive-data-transmission] the verification or reset link is intentionally sent to the address being verified
            Body = body,
        };
        message.To.Add(new MailAddress(to, displayName));

        using var client = new SmtpClient(host, port)
        {
            EnableSsl = configuration.GetValue("Notifications:Email:EnableSsl", true),
            Timeout = timeoutMs,
        };
        var username = configuration["Notifications:Email:Username"];
        var password = configuration["Notifications:Email:Password"];
        if (!string.IsNullOrWhiteSpace(username))
            client.Credentials = new NetworkCredential(username, password);

        try
        {
            await client.SendMailAsync(message, ct);
        }
        catch (Exception ex) when (ex is SmtpException or HttpRequestException or TimeoutException or IOException)
        {
            // never log the recipient or body: a verification or reset link carries a bearer token
            logger.LogWarning(
                "Email delivery failed through the configured SMTP relay; {ErrorType}.",
                ex.GetType().Name);
            throw;
        }
    }
}
