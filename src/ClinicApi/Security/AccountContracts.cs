namespace ClinicApi.Security;

public sealed record SignupRequest(string? Name, string? Email, string? Password);

public sealed record VerifyEmailRequest(string? Token);

public sealed record ResendVerificationRequest(string? Email);

public sealed record ForgotPasswordRequest(string? Email);

public sealed record ResetPasswordRequest(string? Token, string? NewPassword);

public sealed record AccountActionResponse(string Status);
