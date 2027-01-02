namespace ClinicApi.Domain;

public record ClinicUser(
    Guid Id, string Email, string Role, Guid? PatientId, string PasswordHash, long TokenVersion = 1)
{
    public DateTime? EmailVerifiedAtUtc { get; set; }
    public DateTime? DeactivatedAtUtc { get; set; }
}
