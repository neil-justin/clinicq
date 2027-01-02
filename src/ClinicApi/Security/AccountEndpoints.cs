using System.Globalization;
using System.Net.Mail;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Security;

internal static class AccountEndpoints
{
    internal const int MinimumPasswordLength = 12;
    internal const int MaximumPasswordLength = 256;

    public static RouteGroupBuilder MapAccountEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/auth/signup", SignupAsync)
            .Accepts<SignupRequest>("application/json")
            .Produces<AccountActionResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        v1.MapPost("/auth/verify-email", VerifyEmailAsync)
            .Accepts<VerifyEmailRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        v1.MapPost("/auth/resend-verification", ResendVerificationAsync)
            .Accepts<ResendVerificationRequest>("application/json")
            .Produces<AccountActionResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        v1.MapPost("/auth/forgot-password", ForgotPasswordAsync)
            .Accepts<ForgotPasswordRequest>("application/json")
            .Produces<AccountActionResponse>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        v1.MapPost("/auth/reset-password", ResetPasswordAsync)
            .Accepts<ResetPasswordRequest>("application/json")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return v1;
    }

    private static async Task<IResult> SignupAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        INotificationSender sender,
        IConfiguration configuration,
        CancellationToken ct)
    {
        SignupRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<SignupRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (parsed is null)
            return Problem(400, "invalid_body", "Body must contain name, email and password.");
        var name = parsed.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Problem(400, "invalid_body", "name must be between 1 and 200 characters.");
        if (!TryNormalizeEmail(parsed.Email, out var email))
            return Problem(400, "invalid_email", "email must be a valid address.");
        var passwordError = ValidatePassword(parsed.Password);
        if (passwordError is not null)
            return passwordError;

        if (await db.Users.AnyAsync(user => user.Email == email, ct).WaitAsync(ct))
            return Problem(409, "email_taken", "An account with that email already exists.");

        var now = clinicTime.UtcNow;
        if (await db.StaffInvitations.AnyAsync(
                invitation => invitation.Email == email &&
                    invitation.ConsumedAtUtc == null &&
                    invitation.RevokedAtUtc == null &&
                    invitation.ExpiresAtUtc > now, ct)
            .WaitAsync(ct))
            return Problem(409, "email_taken", "An account with that email already exists.");
        var patientId = ClinicId.New();
        var userId = ClinicId.New();
        var (rawToken, tokenHash) = AccountTokens.Create();
        var lifetimeHours = Math.Max(1, configuration.GetValue("Auth:VerificationTokenHours", 24));
        var patient = new Patient(patientId, name, email);
        var user = new ClinicUser(
            userId, email, ClinicAuth.PatientRole, patientId, PasswordHasher.Hash(parsed.Password!))
        {
            EmailVerifiedAtUtc = null,
        };
        var token = new AccountToken
        {
            Id = ClinicId.New(),
            UserId = userId,
            Purpose = AccountTokens.VerifyEmailPurpose,
            TokenHash = tokenHash,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(lifetimeHours),
        };
        db.Patients.Add(patient);
        db.Users.Add(user);
        db.AccountTokens.Add(token);
        AuditTrail.AddSystem(db, request, now, ClinicAuth.PatientRole, "patient.signed_up", "Patient", patientId, patientId);
        try
        {
            await db.SaveChangesAsync(ct).WaitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" } violation &&
                  violation.ConstraintName == "IX_Users_Email")
        {
            return Problem(409, "email_taken", "An account with that email already exists.");
        }

        try
        {
            await sender.SendAccountAsync(
                new AccountNotification(
                    userId, email, name, AccountTokens.VerifyEmailPurpose, Link(configuration, "verify-email", rawToken)),
                ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // the sender logs the failure without the recipient or link; resend-verification can retry
        }
        return Results.Json(new AccountActionResponse("verification_sent"), JsonOptions, statusCode: 202);
    }

    private static async Task<IResult> VerifyEmailAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        VerifyEmailRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<VerifyEmailRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (string.IsNullOrWhiteSpace(parsed?.Token))
            return Problem(400, "invalid_verification_token", "The verification link is invalid or has expired.");

        var hash = AccountTokens.Hash(parsed.Token.Trim());
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var token = await db.AccountTokens.AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.TokenHash == hash &&
                candidate.Purpose == AccountTokens.VerifyEmailPurpose &&
                candidate.ConsumedAtUtc == null &&
                candidate.ExpiresAtUtc > now, ct)
            .WaitAsync(ct);
        if (token is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_verification_token", "The verification link is invalid or has expired.");
        }

        var consumed = await db.AccountTokens
            .Where(candidate => candidate.Id == token.Id && candidate.ConsumedAtUtc == null && candidate.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
            .WaitAsync(ct);
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == token.UserId, ct)
            .WaitAsync(ct);
        if (consumed == 0 || user is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_verification_token", "The verification link is invalid or has expired.");
        }

        await db.Users
            .Where(candidate => candidate.Id == user.Id && candidate.EmailVerifiedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.EmailVerifiedAtUtc, now), ct)
            .WaitAsync(ct);
        AuditTrail.AddSystem(db, request, now, user.Role, "auth.email_verified", "ClinicUser", user.Id, user.PatientId);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> ResendVerificationAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        INotificationSender sender,
        RequestRateLimiter rateLimiter,
        IConfiguration configuration,
        CancellationToken ct)
    {
        ResendVerificationRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<ResendVerificationRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (!TryNormalizeEmail(parsed?.Email, out var email))
            return Problem(400, "invalid_email", "email must be a valid address.");

        if (configuration.GetValue("Auth:VerificationRateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "verification_email",
                email,
                configuration.GetValue("Auth:VerificationRateLimit:PermitLimit", 5),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Auth:VerificationRateLimit:WindowSeconds", 900))),
                ct);
            if (!decision.Allowed)
            {
                request.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, decision.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
                return Problem(429, "verification_rate_limited", "Too many verification emails. Retry later.");
            }
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Email == email && candidate.EmailVerifiedAtUtc == null, ct)
            .WaitAsync(ct);
        if (user is not null)
        {
            var now = clinicTime.UtcNow;
            var (rawToken, tokenHash) = AccountTokens.Create();
            var lifetimeHours = Math.Max(1, configuration.GetValue("Auth:VerificationTokenHours", 24));
            await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
            await db.AccountTokens
                .Where(candidate => candidate.UserId == user.Id &&
                    candidate.Purpose == AccountTokens.VerifyEmailPurpose &&
                    candidate.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
                .WaitAsync(ct);
            db.AccountTokens.Add(new AccountToken
            {
                Id = ClinicId.New(),
                UserId = user.Id,
                Purpose = AccountTokens.VerifyEmailPurpose,
                TokenHash = tokenHash,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddHours(lifetimeHours),
            });
            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            try
            {
                var name = await db.Patients.AsNoTracking()
                    .Where(patient => patient.Id == user.PatientId)
                    .Select(patient => patient.Name)
                    .SingleOrDefaultAsync(ct)
                    .WaitAsync(ct) ?? "Patient";
                await sender.SendAccountAsync(
                    new AccountNotification(
                        user.Id, user.Email, name, AccountTokens.VerifyEmailPurpose,
                        Link(configuration, "verify-email", rawToken)),
                    ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }
        return Results.Json(new AccountActionResponse("verification_sent"), JsonOptions, statusCode: 202);
    }

    private static async Task<IResult> ForgotPasswordAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        INotificationSender sender,
        RequestRateLimiter rateLimiter,
        IConfiguration configuration,
        CancellationToken ct)
    {
        ForgotPasswordRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<ForgotPasswordRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (!TryNormalizeEmail(parsed?.Email, out var email))
            return Problem(400, "invalid_email", "email must be a valid address.");

        if (configuration.GetValue("Auth:PasswordResetRateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "password_reset",
                email,
                configuration.GetValue("Auth:PasswordResetRateLimit:PermitLimit", 5),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Auth:PasswordResetRateLimit:WindowSeconds", 900))),
                ct);
            if (!decision.Allowed)
            {
                request.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, decision.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
                return Problem(429, "password_reset_rate_limited", "Too many reset emails. Retry later.");
            }
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.Email == email && candidate.EmailVerifiedAtUtc != null, ct)
            .WaitAsync(ct);
        if (user is not null)
        {
            var now = clinicTime.UtcNow;
            var (rawToken, tokenHash) = AccountTokens.Create();
            var lifetimeMinutes = Math.Max(1, configuration.GetValue("Auth:ResetTokenMinutes", 60));
            await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
            await db.AccountTokens
                .Where(candidate => candidate.UserId == user.Id &&
                    candidate.Purpose == AccountTokens.ResetPasswordPurpose &&
                    candidate.ConsumedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
                .WaitAsync(ct);
            db.AccountTokens.Add(new AccountToken
            {
                Id = ClinicId.New(),
                UserId = user.Id,
                Purpose = AccountTokens.ResetPasswordPurpose,
                TokenHash = tokenHash,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.AddMinutes(lifetimeMinutes),
            });
            await db.SaveChangesAsync(ct).WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            try
            {
                var name = await db.Patients.AsNoTracking()
                    .Where(patient => patient.Id == user.PatientId)
                    .Select(patient => patient.Name)
                    .SingleOrDefaultAsync(ct)
                    .WaitAsync(ct) ?? "Patient";
                await sender.SendAccountAsync(
                    new AccountNotification(
                        user.Id, user.Email, name, AccountTokens.ResetPasswordPurpose,
                        Link(configuration, "reset-password", rawToken)),
                    ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }
        }
        return Results.Json(new AccountActionResponse("reset_requested"), JsonOptions, statusCode: 202);
    }

    private static async Task<IResult> ResetPasswordAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        ResetPasswordRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<ResetPasswordRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (string.IsNullOrWhiteSpace(parsed?.Token))
            return Problem(400, "invalid_reset_token", "The reset link is invalid or has expired.");
        var passwordError = ValidatePassword(parsed.NewPassword);
        if (passwordError is not null)
            return passwordError;

        var hash = AccountTokens.Hash(parsed.Token.Trim());
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var token = await db.AccountTokens.AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.TokenHash == hash &&
                candidate.Purpose == AccountTokens.ResetPasswordPurpose &&
                candidate.ConsumedAtUtc == null &&
                candidate.ExpiresAtUtc > now, ct)
            .WaitAsync(ct);
        if (token is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_reset_token", "The reset link is invalid or has expired.");
        }

        var consumed = await db.AccountTokens
            .Where(candidate => candidate.Id == token.Id && candidate.ConsumedAtUtc == null && candidate.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
            .WaitAsync(ct);
        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == token.UserId, ct)
            .WaitAsync(ct);
        if (consumed == 0 || user is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_reset_token", "The reset link is invalid or has expired.");
        }

        var passwordHash = PasswordHasher.Hash(parsed.NewPassword!);
        await db.Users
            .Where(candidate => candidate.Id == user.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.PasswordHash, passwordHash)
                .SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1), ct)
            .WaitAsync(ct);
        await db.AccountTokens
            .Where(candidate => candidate.UserId == user.Id &&
                candidate.Purpose == AccountTokens.ResetPasswordPurpose &&
                candidate.ConsumedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
            .WaitAsync(ct);
        await db.RefreshTokens
            .Where(candidate => candidate.UserId == user.Id && candidate.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.RevokedAtUtc, now), ct)
            .WaitAsync(ct);
        AuditTrail.AddSystem(
            db, request, now, user.Role, "auth.password_reset", "ClinicUser", user.Id, user.PatientId);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return Results.NoContent();
    }

    internal static bool TryNormalizeEmail(string? input, out string email)
    {
        email = "";
        var trimmed = input?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 320 || !MailAddress.TryCreate(trimmed, out var parsed))
            return false;
        if (!string.Equals(parsed.Address, trimmed, StringComparison.Ordinal))
            return false;
        email = trimmed;
        return true;
    }

    internal static IResult? ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) ||
            password.Length < MinimumPasswordLength ||
            password.Length > MaximumPasswordLength)
            return Problem(
                400, "invalid_password",
                $"Password must be between {MinimumPasswordLength} and {MaximumPasswordLength} characters.");
        return null;
    }

    internal static string Link(IConfiguration configuration, string path, string token)
    {
        var baseUrl = (configuration["Auth:PublicBaseUrl"] ?? "http://localhost:4200").TrimEnd('/');
        return $"{baseUrl}/{path}?token={Uri.EscapeDataString(token)}";
    }
}
