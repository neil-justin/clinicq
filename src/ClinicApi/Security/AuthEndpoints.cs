using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Api;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Security;

internal static class AuthEndpoints
{
    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapPost("/auth/token", IssueTokenAsync)
            .Accepts<TokenRequest>("application/json")
            .Produces<TokenResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        v1.MapPost("/auth/refresh", RefreshSessionAsync)
            .Accepts<RefreshTokenRequest>("application/json")
            .Produces<TokenResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        v1.MapPost("/auth/revoke", RevokeTokensAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();
        v1.MapPost("/auth/google", GoogleAuthEndpoints.SignInAsync)
            .Accepts<GoogleSignInRequest>("application/json")
            .Produces<TokenResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return v1;
    }

    private static async Task<IResult> IssueTokenAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        ClinicDbContext writeDb,
        AuthTokenIssuer issuer,
        RequestRateLimiter rateLimiter,
        ClinicTime clinicTime,
        IConfiguration configuration,
        CancellationToken ct)
    {
        TokenRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<TokenRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }

        if (string.IsNullOrWhiteSpace(parsed?.Email) || string.IsNullOrWhiteSpace(parsed.Password))
            return Problem(400, "invalid_body", "Body must contain email and password.");

        var email = parsed.Email.Trim().ToLowerInvariant();
        if (configuration.GetValue("Auth:LoginRateLimit:Enabled", true))
        {
            var decision = await rateLimiter.AcquireAsync(
                "login",
                email,
                configuration.GetValue("Auth:LoginRateLimit:PermitLimit", 10),
                TimeSpan.FromSeconds(Math.Max(1, configuration.GetValue("Auth:LoginRateLimit:WindowSeconds", 60))),
                ct);
            if (!decision.Allowed)
            {
                request.HttpContext.Response.Headers.RetryAfter =
                    Math.Max(1, decision.RetryAfterSeconds).ToString(CultureInfo.InvariantCulture);
                return Problem(429, "login_rate_limited", "Too many login attempts. Retry later.");
            }
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Email == email, ct)
            .WaitAsync(ct);
        if (user is null || !PasswordHasher.Verify(parsed.Password, user.PasswordHash))
            return Problem(401, "invalid_credentials", "Email or password is incorrect.");
        if (user.DeactivatedAtUtc is not null)
            return Problem(403, "account_deactivated", "This account is deactivated.");
        if (user.EmailVerifiedAtUtc is null)
            return Problem(403, "email_not_verified", "Verify your email before signing in.");

        var response = await IssueSessionAsync(writeDb, issuer, clinicTime, configuration, user, null, ct);
        return Results.Json(response, JsonOptions);
    }

    private static async Task<IResult> RefreshSessionAsync(
        HttpRequest request,
        ClinicDbContext db,
        AuthTokenIssuer issuer,
        ClinicTime clinicTime,
        IConfiguration configuration,
        CancellationToken ct)
    {
        RefreshTokenRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<RefreshTokenRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (string.IsNullOrWhiteSpace(parsed?.RefreshToken))
            return Problem(400, "invalid_body", "Body must contain refreshToken.");

        var hash = AccountTokens.Hash(parsed.RefreshToken.Trim());
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var stored = await db.RefreshTokens.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.TokenHash == hash, ct)
            .WaitAsync(ct);
        if (stored is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(401, "invalid_refresh_token", "The refresh token is invalid or expired.");
        }

        if (stored.ConsumedAtUtc is not null)
        {
            await db.RefreshTokens
                .Where(candidate => candidate.FamilyId == stored.FamilyId && candidate.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.RevokedAtUtc, now), ct)
                .WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return Problem(401, "invalid_refresh_token", "The refresh token is invalid or expired.");
        }
        if (stored.RevokedAtUtc is not null || stored.ExpiresAtUtc <= now)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(401, "invalid_refresh_token", "The refresh token is invalid or expired.");
        }

        var consumed = await db.RefreshTokens
            .Where(candidate =>
                candidate.Id == stored.Id &&
                candidate.ConsumedAtUtc == null &&
                candidate.RevokedAtUtc == null &&
                candidate.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
            .WaitAsync(ct);
        if (consumed == 0)
        {
            await db.RefreshTokens
                .Where(candidate => candidate.FamilyId == stored.FamilyId && candidate.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.RevokedAtUtc, now), ct)
                .WaitAsync(ct);
            await transaction.CommitAsync(ct).WaitAsync(ct);
            return Problem(401, "invalid_refresh_token", "The refresh token is invalid or expired.");
        }

        var user = await db.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == stored.UserId, ct)
            .WaitAsync(ct);
        if (user is null || user.EmailVerifiedAtUtc is null || user.DeactivatedAtUtc is not null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(401, "invalid_refresh_token", "The refresh token is invalid or expired.");
        }

        var response = await IssueSessionAsync(
            db, issuer, clinicTime, configuration, user, stored.FamilyId, ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return Results.Json(response, JsonOptions);
    }

    private static async Task<IResult> RevokeTokensAsync(
        ClaimsPrincipal user, ClinicDbContext db, ClinicTime clinicTime, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var userId))
            return Problem(401, "unauthenticated", "Send a valid bearer token.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var updated = await db.Users
            .Where(candidate => candidate.Id == userId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1),
                ct)
            .WaitAsync(ct);
        if (updated == 0)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(404, "user_not_found", "No user with that id.");
        }
        var now = clinicTime.UtcNow;
        await db.RefreshTokens
            .Where(candidate => candidate.UserId == userId && candidate.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.RevokedAtUtc, now), ct)
            .WaitAsync(ct);
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return Results.NoContent();
    }

    internal static async Task<TokenResponse> IssueSessionAsync(
        ClinicDbContext db,
        AuthTokenIssuer issuer,
        ClinicTime clinicTime,
        IConfiguration configuration,
        ClinicUser user,
        Guid? familyId,
        CancellationToken ct)
    {
        var now = clinicTime.UtcNow;
        var (rawRefresh, refreshHash) = AccountTokens.Create();
        var refreshDays = Math.Max(1, configuration.GetValue("Auth:RefreshTokenDays", 30));
        var refreshExpiresAtUtc = now.AddDays(refreshDays);
        db.RefreshTokens.Add(new RefreshToken
        {
            Id = ClinicId.New(),
            FamilyId = familyId ?? ClinicId.New(),
            UserId = user.Id,
            TokenHash = refreshHash,
            CreatedAtUtc = now,
            ExpiresAtUtc = refreshExpiresAtUtc,
        });
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        var token = issuer.Issue(user);
        return new TokenResponse(
            token.Token, token.ExpiresAtUtc, token.Role, rawRefresh, refreshExpiresAtUtc);
    }
}
