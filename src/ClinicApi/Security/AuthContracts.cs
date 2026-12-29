namespace ClinicApi.Security;

public sealed record TokenRequest(string? Email, string? Password);

public sealed record TokenResponse(
    string Token,
    DateTime ExpiresAtUtc,
    string Role,
    string RefreshToken,
    DateTime RefreshTokenExpiresAtUtc);

public sealed record RefreshTokenRequest(string? RefreshToken);

public sealed record GoogleSignInRequest(string? IdToken);
