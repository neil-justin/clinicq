using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicApi.Security;

public sealed class GoogleAuthOptions
{
    public string Mode { get; set; } = "google";
    public string WebClientId { get; set; } = "";
    public string AndroidClientId { get; set; } = "";
    public string JwksUrl { get; set; } = "https://www.googleapis.com/oauth2/v3/certs";
    public string Issuer { get; set; } = "https://accounts.google.com";
    public int CacheSeconds { get; set; } = 3600;
    public int TimeoutMs { get; set; } = 5000;
    public int RetryDelayMs { get; set; } = 200;

    public string[] AllowedClientIds()
    {
        var values = new[] { WebClientId, AndroidClientId }
            .SelectMany(value => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return values;
    }

    public string[] AllowedIssuers()
    {
        var configured = string.IsNullOrWhiteSpace(Issuer)
            ? "https://accounts.google.com"
            : Issuer.Trim();
        return new[] { configured, "https://accounts.google.com", "accounts.google.com" }
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}

public sealed record GoogleIdentity(string Subject, string Email, string Name);

public sealed class GoogleTokenException(string message) : Exception(message);

public sealed class GoogleVerificationUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);

public interface IGoogleTokenVerifier
{
    Task<GoogleIdentity> VerifyAsync(string idToken, CancellationToken ct);
}

/// <summary>Verifies Google ID tokens with cached Google JWKS, timeout/retry and strict claims.</summary>
public sealed class GoogleJwksTokenVerifier(
    HttpClient httpClient,
    GoogleAuthOptions options,
    TimeProvider timeProvider) : IGoogleTokenVerifier
{
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private IReadOnlyList<SecurityKey> _keys = [];
    private DateTimeOffset _keysExpireAtUtc = DateTimeOffset.MinValue;

    public async Task<GoogleIdentity> VerifyAsync(string idToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idToken) || idToken.Length > 8192)
            throw new GoogleTokenException("Google ID token is missing.");
        var audiences = options.AllowedClientIds();
        if (audiences.Length == 0)
            throw new GoogleVerificationUnavailableException("Google client IDs are not configured.");

        var keys = await GetKeysAsync(false, ct);
        var identity = await ValidateAsync(idToken, keys, audiences);
        if (identity is not null) return identity;

        // Google rotates signing keys; retry once with a forced JWKS refresh
        keys = await GetKeysAsync(true, ct);
        identity = await ValidateAsync(idToken, keys, audiences);
        return identity ?? throw new GoogleTokenException("Google ID token is invalid.");
    }

    private async Task<GoogleIdentity?> ValidateAsync(
        string idToken, IReadOnlyList<SecurityKey> keys, string[] audiences)
    {
        try
        {
            var result = await _handler.ValidateTokenAsync(idToken, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuers = options.AllowedIssuers(),
                ValidateAudience = true,
                ValidAudiences = audiences,
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = keys,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                LifetimeValidator = (notBefore, expires, _, _) =>
                {
                    var now = timeProvider.GetUtcNow().UtcDateTime;
                    var skew = TimeSpan.FromSeconds(30);
                    if (notBefore.HasValue && notBefore.Value > now.Add(skew)) return false;
                    return expires.HasValue && expires.Value > now.Subtract(skew);
                },
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            });
            if (!result.IsValid) return null;
            return ExtractIdentity(result.ClaimsIdentity);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static GoogleIdentity? ExtractIdentity(ClaimsIdentity identity)
    {
        var subject = identity.FindFirst("sub")?.Value?.Trim();
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255) return null;

        var email = identity.FindFirst("email")?.Value?.Trim().ToLowerInvariant();
        if (!TryNormalizeEmail(email, out var normalizedEmail)) return null;

        var verified = identity.FindFirst("email_verified")?.Value;
        if (!bool.TryParse(verified, out var emailVerified) || !emailVerified) return null;

        var name = identity.FindFirst("name")?.Value?.Trim() ?? "";
        if (name.Length > 200) name = name[..200];
        return new GoogleIdentity(subject, normalizedEmail, name);
    }

    private static bool TryNormalizeEmail(string? value, out string email)
    {
        email = value ?? "";
        if (string.IsNullOrWhiteSpace(email) || email.Length > 320) return false;
        if (!MailAddress.TryCreate(email, out var parsed)) return false;
        return string.Equals(parsed.Address, email, StringComparison.Ordinal);
    }

    private async Task<IReadOnlyList<SecurityKey>> GetKeysAsync(bool forceRefresh, CancellationToken ct)
    {
        if (!forceRefresh && _keys.Count > 0 && timeProvider.GetUtcNow() < _keysExpireAtUtc)
            return _keys;
        await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!forceRefresh && _keys.Count > 0 && timeProvider.GetUtcNow() < _keysExpireAtUtc)
                return _keys;
            var json = await FetchJwksAsync(ct).ConfigureAwait(false);
            JsonWebKeySet set;
            try
            {
                set = new JsonWebKeySet(json);
            }
            catch (Exception ex)
            {
                throw new GoogleVerificationUnavailableException("Google JWKS response was invalid.", ex);
            }
            var keys = set.GetSigningKeys().ToList();
            if (keys.Count == 0)
                throw new GoogleVerificationUnavailableException("Google JWKS contained no signing keys.");
            _keys = keys;
            _keysExpireAtUtc = timeProvider.GetUtcNow().AddSeconds(Math.Max(60, options.CacheSeconds));
            return _keys;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<string> FetchJwksAsync(CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= 1; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(Math.Max(100, options.TimeoutMs));
                using var response = await httpClient.GetAsync(options.JwksUrl, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is not (HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError))
                    throw new GoogleVerificationUnavailableException(
                        $"Google JWKS returned {(int)response.StatusCode}.");
                last = new HttpRequestException($"Google JWKS returned {(int)response.StatusCode}.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                last = new TimeoutException("Google JWKS request timed out.");
            }
            catch (HttpRequestException ex)
            {
                last = ex;
            }
            if (attempt == 0 && options.RetryDelayMs > 0)
                await Task.Delay(options.RetryDelayMs, ct).ConfigureAwait(false);
        }
        throw new GoogleVerificationUnavailableException("Google JWKS is unavailable.", last);
    }
}

/// <summary>CI/development verifier for unsigned fake.<base64url-json> tokens; never enabled in production.</summary>
public sealed class FakeGoogleTokenVerifier(GoogleAuthOptions options, TimeProvider timeProvider) : IGoogleTokenVerifier
{
    public Task<GoogleIdentity> VerifyAsync(string idToken, CancellationToken ct)
    {
        var audiences = options.AllowedClientIds();
        if (audiences.Length == 0)
            throw new GoogleVerificationUnavailableException("Google client IDs are not configured.");
        if (string.IsNullOrWhiteSpace(idToken) || !idToken.StartsWith("fake.", StringComparison.Ordinal))
            throw new GoogleTokenException("Google ID token is invalid.");
        try
        {
            var payload = Base64UrlEncoder.Decode(idToken["fake.".Length..]);
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var subject = root.TryGetProperty("sub", out var sub) ? sub.GetString()?.Trim() : null;
            var email = root.TryGetProperty("email", out var emailElement)
                ? emailElement.GetString()?.Trim().ToLowerInvariant()
                : null;
            var name = root.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString()?.Trim() ?? ""
                : "";
            var issuer = root.TryGetProperty("iss", out var issuerElement) ? issuerElement.GetString() : null;
            var verified = root.TryGetProperty("email_verified", out var verifiedElement) &&
                verifiedElement.ValueKind == JsonValueKind.True;
            var expires = root.TryGetProperty("exp", out var expElement) ? expElement.GetInt64() : 0;
            if (string.IsNullOrWhiteSpace(subject) || subject.Length > 255) throw new GoogleTokenException("Google token has no subject.");
            if (string.IsNullOrWhiteSpace(email) || email.Length > 320 || !MailAddress.TryCreate(email, out var parsed) ||
                !string.Equals(parsed.Address, email, StringComparison.Ordinal))
                throw new GoogleTokenException("Google token has no valid email.");
            if (!verified) throw new GoogleTokenException("Google email is not verified.");
            if (issuer is null || !options.AllowedIssuers().Contains(issuer, StringComparer.Ordinal))
                throw new GoogleTokenException("Google token issuer is invalid.");
            if (expires <= timeProvider.GetUtcNow().ToUnixTimeSeconds())
                throw new GoogleTokenException("Google token is expired.");
            if (!AudienceAllowed(root, audiences))
                throw new GoogleTokenException("Google token audience is invalid.");
            if (name.Length > 200) name = name[..200];
            return Task.FromResult(new GoogleIdentity(subject, email, name));
        }
        catch (GoogleTokenException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new GoogleTokenException("Google ID token is invalid.");
        }
    }

    private static bool AudienceAllowed(JsonElement root, string[] audiences)
    {
        if (!root.TryGetProperty("aud", out var audience)) return false;
        if (audience.ValueKind == JsonValueKind.String)
            return audiences.Contains(audience.GetString(), StringComparer.Ordinal);
        if (audience.ValueKind == JsonValueKind.Array)
            return audience.EnumerateArray()
                .Any(item => item.ValueKind == JsonValueKind.String &&
                    audiences.Contains(item.GetString(), StringComparer.Ordinal));
        return false;
    }
}

public static class FakeGoogleToken
{
    public static string Create(
        string subject,
        string email,
        string name,
        string audience,
        DateTimeOffset expiresAtUtc,
        bool emailVerified = true,
        string issuer = "https://accounts.google.com")
    {
        var payload = JsonSerializer.Serialize(new
        {
            sub = subject,
            email,
            email_verified = emailVerified,
            name,
            iss = issuer,
            aud = audience,
            exp = expiresAtUtc.ToUnixTimeSeconds(),
        });
        return "fake." + Base64UrlEncoder.Encode(payload);
    }
}

public static class GoogleAuthSetup
{
    public static IServiceCollection AddClinicGoogleAuth(
        this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        var mode = (configuration["Auth:Google:Mode"] ?? "google").Trim();
        if (string.Equals(mode, "fake", StringComparison.OrdinalIgnoreCase) &&
            !environment.IsEnvironment("Testing") && !environment.IsDevelopment())
            throw new InvalidOperationException("Auth:Google:Mode=fake is only allowed in Testing or Development.");
        services.AddSingleton(serviceProvider =>
            serviceProvider.GetRequiredService<IConfiguration>().GetSection("Auth:Google").Get<GoogleAuthOptions>() ??
            new GoogleAuthOptions());
        services.AddHttpClient("GoogleJwks");
        services.AddSingleton<IGoogleTokenVerifier>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<GoogleAuthOptions>();
            var clock = serviceProvider.GetRequiredService<TimeProvider>();
            if (string.Equals(options.Mode, "fake", StringComparison.OrdinalIgnoreCase))
                return new FakeGoogleTokenVerifier(options, clock);
            return new GoogleJwksTokenVerifier(
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("GoogleJwks"),
                options,
                clock);
        });
        return services;
    }
}
