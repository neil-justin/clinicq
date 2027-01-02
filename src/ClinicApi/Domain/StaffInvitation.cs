namespace ClinicApi.Domain;

public sealed record StaffInvitation(
    Guid Id,
    string Email,
    string Role,
    string TokenHash,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc)
{
    public DateTime? ConsumedAtUtc { get; set; }
    public DateTime? RevokedAtUtc { get; set; }
}
