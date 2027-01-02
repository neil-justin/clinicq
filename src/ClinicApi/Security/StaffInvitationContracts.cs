namespace ClinicApi.Security;

public sealed record InviteStaffRequest(string? Email, string? Role);

public sealed record StaffInvitationResponse(
    Guid Id,
    string Email,
    string Role,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc);

public sealed record AcceptInvitationRequest(string? Token, string? Name, string? Password);
