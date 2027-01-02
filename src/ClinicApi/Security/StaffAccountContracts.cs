namespace ClinicApi.Security;

public sealed record StaffAccountResponse(
    Guid Id,
    string Email,
    string Role,
    DateTime? DeactivatedAtUtc,
    bool IsCurrentUser = false);

public sealed record UpdateStaffAccountRequest(string? Role, bool? Active);
