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
        v1.MapPost("/auth/revoke", RevokeTokensAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .RequireAuthorization();
        return v1;
    }

    private static async Task<IResult> IssueTokenAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        AuthTokenIssuer issuer,
        RequestRateLimiter rateLimiter,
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
        if (user.EmailVerifiedAtUtc is null)
            return Problem(403, "email_not_verified", "Verify your email before signing in.");

        var token = issuer.Issue(user);
        return Results.Json(
            new TokenResponse(token.Token, token.ExpiresAtUtc, token.Role), JsonOptions);
    }

    private static async Task<IResult> RevokeTokensAsync(
        ClaimsPrincipal user, ClinicDbContext db, CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var userId))
            return Problem(401, "unauthenticated", "Send a valid bearer token.");

        var updated = await db.Users
            .Where(candidate => candidate.Id == userId)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1),
                ct)
            .WaitAsync(ct);
        return updated == 0
            ? Problem(404, "user_not_found", "No user with that id.")
            : Results.NoContent();
    }
}
