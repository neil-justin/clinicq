namespace ClinicApi.Security;

public sealed record StaffAccountResponse(
    Guid Id,
    string Email,
    string Role,
    DateTime? DeactivatedAtUtc);

public sealed record UpdateStaffAccountRequest(string? Role, bool? Active);
