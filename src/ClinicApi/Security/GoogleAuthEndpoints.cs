using System.Globalization;
using System.Text.Json;
using ClinicApi.Api;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Security;

internal static class GoogleAuthEndpoints
{
    private const string Provider = "google";

    public static async Task<IResult> SignInAsync(
        HttpRequest request,
        ClinicDbContext db,
        IGoogleTokenVerifier verifier,
        AuthTokenIssuer issuer,
        RequestRateLimiter rateLimiter,
        ClinicTime clinicTime,
        IConfiguration configuration,
        CancellationToken ct)
    {
        GoogleSignInRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<GoogleSignInRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (string.IsNullOrWhiteSpace(parsed?.IdToken))
            return Problem(400, "invalid_body", "Body must contain idToken.");

        GoogleIdentity identity;
        try
        {
            identity = await verifier.VerifyAsync(parsed.IdToken.Trim(), ct);
        }
        catch (GoogleTokenException)
        {
            return Problem(401, "invalid_google_token", "Google sign-in could not be verified.");
        }
        catch (GoogleVerificationUnavailableException)
        {
            return Problem(503, "google_signin_unavailable", "Google sign-in is temporarily unavailable.");
        }

        if (configuration.GetValue("Auth:Google:LoginRateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "google_login",
                identity.Subject,
                configuration.GetValue("Auth:Google:LoginRateLimit:PermitLimit", 20),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Auth:Google:LoginRateLimit:WindowSeconds", 60))),
                ct);
            if (!decision.Allowed)
            {
                request.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, decision.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
                return Problem(429, "google_login_rate_limited", "Too many Google sign-in attempts. Retry later.");
            }
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        try
        {
            var now = clinicTime.UtcNow;
            var external = await db.ExternalLogins.AsNoTracking()
                .SingleOrDefaultAsync(login =>
                    login.Provider == Provider && login.ProviderSubject == identity.Subject, ct)
                .WaitAsync(ct);
            ClinicUser? user = external is null
                ? null
                : await db.Users.AsNoTracking()
                    .SingleOrDefaultAsync(candidate => candidate.Id == external.UserId, ct)
                    .WaitAsync(ct);

            var isNewPatient = false;
            if (user is null)
            {
                var existing = await db.Users.AsNoTracking()
                    .SingleOrDefaultAsync(candidate => candidate.Email == identity.Email, ct)
                    .WaitAsync(ct);
                if (existing is not null)
                {
                    if (existing.DeactivatedAtUtc is not null)
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return Problem(403, "account_deactivated", "This account is deactivated.");
                    }
                    if (existing.EmailVerifiedAtUtc is null)
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return Problem(
                            409, "email_not_verified",
                            "Verify the existing account before linking Google sign-in.");
                    }
                    user = existing;
                    db.ExternalLogins.Add(new ExternalLogin
                    {
                        Id = ClinicId.New(),
                        UserId = existing.Id,
                        Provider = Provider,
                        ProviderSubject = identity.Subject,
                        CreatedAtUtc = now,
                    });
                }
                else
                {
                    if (await db.StaffInvitations.AnyAsync(
                            invitation => invitation.Email == identity.Email &&
                                invitation.ConsumedAtUtc == null &&
                                invitation.RevokedAtUtc == null &&
                                invitation.ExpiresAtUtc > now, ct)
                        .WaitAsync(ct))
                    {
                        await transaction.RollbackAsync(ct).WaitAsync(ct);
                        return Problem(409, "email_taken", "An account with that email already exists.");
                    }
                    isNewPatient = true;
                    var patientId = ClinicId.New();
                    var userId = ClinicId.New();
                    var name = string.IsNullOrWhiteSpace(identity.Name) ? "Patient" : identity.Name;
                    if (name.Length > 200) name = name[..200];
                    db.Patients.Add(new Patient(patientId, name, identity.Email));
                    user = new ClinicUser(
                        userId, identity.Email, ClinicAuth.PatientRole, patientId, string.Empty)
                    {
                        EmailVerifiedAtUtc = now,
                    };
                    db.Users.Add(user);
                    db.ExternalLogins.Add(new ExternalLogin
                    {
                        Id = ClinicId.New(),
                        UserId = userId,
                        Provider = Provider,
                        ProviderSubject = identity.Subject,
                        CreatedAtUtc = now,
                    });
                }
            }
            else if (user.EmailVerifiedAtUtc is null)
            {
                await db.Users
                    .Where(candidate => candidate.Id == user.Id && candidate.EmailVerifiedAtUtc == null)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.EmailVerifiedAtUtc, now), ct)
                    .WaitAsync(ct);
                user.EmailVerifiedAtUtc = now;
            }

            if (user.DeactivatedAtUtc is not null)
            {
                await transaction.RollbackAsync(ct).WaitAsync(ct);
                return Problem(403, "account_deactivated", "This account is deactivated.");
            }

            AuditTrail.AddSystem(
                db, request, now, user.Role, "auth.google_signin", "ClinicUser", user.Id, user.PatientId,
                new { provider = Provider, newPatient = isNewPatient });
            var response = await AuthEndpoints.IssueSessionAsync(
                db, issuer, clinicTime, configuration, user, null, ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return Results.Json(response, JsonOptions);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" })
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(409, "account_conflict", "This Google account could not be linked. Try again.");
        }
    }
}
