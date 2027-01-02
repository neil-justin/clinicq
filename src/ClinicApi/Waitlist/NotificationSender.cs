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
    string Link)
{
    public (string Subject, string Body) Compose() => Purpose switch
    {
        "verify_email" => (
            "Verify your clinic account",
            $"Use this link to verify your email address:\n\n{Link}\n\n"
            + "If you did not create an account, ignore this message."),
        "reset_password" => (
            "Reset your clinic password",
            $"Use this link to reset your password:\n\n{Link}\n\n"
            + "If you did not request a reset, ignore this message."),
        "staff_invite" => (
            "You're invited to join Clinicq",
            $"Use this link to set up your Clinicq staff account:\n\n{Link}\n\n"
            + "If you were not expecting this invitation, ignore this message."),
        _ => ("Clinic account notice", Link),
    };
}

public interface INotificationSender
{
    Task SendAsync(WaitlistNotification notification, CancellationToken ct);

    Task SendAccountAsync(AccountNotification notification, CancellationToken ct);
}
