using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicApi.Security;

/// <summary>Wires bearer-token authentication and capability-based authorization policies.</summary>
public static class ClinicAuth
{
    public const string PatientRole = "patient";
    public const string StaffRole = "staff";
    public const string AdminRole = "admin";
    public const string PatientIdClaim = "patient_id";
    public const string TokenVersionClaim = "ver";
    public const string PatientSelfPolicy = "patient.self";
    public const string ClinicOperationsPolicy = "clinic.operations";
    public const string StaffManagementPolicy = "staff.manage";

    private static readonly IReadOnlyDictionary<string, string[]> RoleCapabilities =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [PatientRole] = [PatientSelfPolicy],
            [StaffRole] = [ClinicOperationsPolicy],
            [AdminRole] = [ClinicOperationsPolicy, StaffManagementPolicy],
        };

    /// <summary>Returns true when the caller's role grants the requested capability.</summary>
    public static bool HasCapability(ClaimsPrincipal user, string capability) =>
        RoleCapabilities.Any(entry =>
            user.IsInRole(entry.Key) &&
            entry.Value.Contains(capability, StringComparer.Ordinal));

    /// <summary>Returns the role recorded on audit rows for the caller.</summary>
    public static string RoleOf(ClaimsPrincipal user) =>
        user.IsInRole(AdminRole) ? AdminRole :
        user.IsInRole(StaffRole) ? StaffRole :
        PatientRole;

    public static IServiceCollection AddClinicAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(serviceProvider =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            return new AuthTokenIssuer(
                ReadSigningKey(config),
                config["Auth:Issuer"] ?? "clinic-api",
                config["Auth:Audience"] ?? "clinic-clients",
                config.GetValue("Auth:TokenLifetimeMinutes", 60),
                serviceProvider.GetRequiredService<TimeProvider>());
        });

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, config) =>
            {
                var signingKey = ReadSigningKey(config);
                var issuer = config["Auth:Issuer"] ?? "clinic-api";
                var audience = config["Auth:Audience"] ?? "clinic-clients";
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    RoleClaimType = "role",
                    NameClaimType = "sub",
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var versionClaim = context.Principal?.FindFirst(TokenVersionClaim)?.Value;
                        // tokens issued before versioning existed stay valid until they expire
                        if (string.IsNullOrEmpty(versionClaim))
                            return;
                        var subject = context.Principal?.FindFirst("sub")?.Value;
                        if (!long.TryParse(versionClaim, out var version) ||
                            !Guid.TryParse(subject, out var userId))
                        {
                            context.Fail("Token is revoked.");
                            return;
                        }

                        var db = context.HttpContext.RequestServices.GetRequiredService<ClinicReadDbContext>();
                        var current = await db.Users.AsNoTracking()
                            .Where(user => user.Id == userId)
                            .Select(user => (long?)user.TokenVersion)
                            .SingleOrDefaultAsync(context.HttpContext.RequestAborted)
                            .ConfigureAwait(false);
                        if (current != version)
                            context.Fail("Token is revoked.");
                    },
                    OnChallenge = async context =>
                    {
                        context.HandleResponse();
                        context.Response.Headers.WWWAuthenticate = "Bearer";
                        await Results.Problem(
                            statusCode: StatusCodes.Status401Unauthorized,
                            title: "unauthenticated",
                            detail: "Send a valid bearer token.",
                            extensions: new Dictionary<string, object?> { ["code"] = "unauthenticated" })
                            .ExecuteAsync(context.HttpContext);
                    },
                    OnForbidden = async context =>
                    {
                        await Results.Problem(
                            statusCode: StatusCodes.Status403Forbidden,
                            title: "forbidden",
                            detail: "Your role cannot access this endpoint.",
                            extensions: new Dictionary<string, object?> { ["code"] = "forbidden" })
                            .ExecuteAsync(context.HttpContext);
                    },
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(PatientSelfPolicy, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context => HasCapability(context.User, PatientSelfPolicy)))
            .AddPolicy(ClinicOperationsPolicy, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context => HasCapability(context.User, ClinicOperationsPolicy)))
            .AddPolicy(StaffManagementPolicy, policy =>
                policy.RequireAuthenticatedUser()
                    .RequireAssertion(context => HasCapability(context.User, StaffManagementPolicy)));

        return services;
    }

    private static string ReadSigningKey(IConfiguration configuration)
    {
        var signingKey = configuration["Auth:SigningKey"];
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
            throw new InvalidOperationException("Auth:SigningKey must be set to at least 32 bytes.");
        return signingKey;
    }
}

public sealed record IssuedToken(string Token, DateTime ExpiresAtUtc, string Role);

/// <summary>Signs short-lived bearer tokens with the service's HMAC key.</summary>
public sealed class AuthTokenIssuer
{
    private readonly SigningCredentials _credentials;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly int _lifetimeMinutes;
    private readonly TimeProvider _timeProvider;
    private readonly JsonWebTokenHandler _handler = new();

    public AuthTokenIssuer(
        string signingKey,
        string issuer,
        string audience,
        int lifetimeMinutes,
        TimeProvider timeProvider)
    {
        _credentials = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            SecurityAlgorithms.HmacSha256);
        _issuer = issuer;
        _audience = audience;
        _lifetimeMinutes = lifetimeMinutes;
        _timeProvider = timeProvider;
    }

    public IssuedToken Issue(ClinicUser user, bool includeVersion = true)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var expires = now.AddMinutes(_lifetimeMinutes);
        var claims = new List<Claim>
        {
            new("sub", user.Id.ToString()),
            new("role", user.Role),
            new("jti", Guid.NewGuid().ToString("N")),
        };
        if (includeVersion)
            claims.Add(new Claim(ClinicAuth.TokenVersionClaim, user.TokenVersion.ToString(CultureInfo.InvariantCulture)));
        if (user.PatientId is { } patientId)
            claims.Add(new Claim(ClinicAuth.PatientIdClaim, patientId.ToString()));

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _issuer,
            Audience = _audience,
            Subject = new ClaimsIdentity(claims),
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            SigningCredentials = _credentials,
        });
        return new IssuedToken(token, expires, user.Role);
    }
}

/// <summary>Wraps the ASP.NET Core Identity PBKDF2 password hasher used for stored credentials.</summary>
public static class PasswordHasher
{
    private static readonly Microsoft.AspNetCore.Identity.PasswordHasher<ClinicUser> Hasher = new();
    private static readonly ClinicUser FormatUser = new(Guid.Empty, "", ClinicAuth.PatientRole, null, "");

    public static string Hash(string password) => Hasher.HashPassword(FormatUser, password);

    public static bool Verify(string password, string stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return false;
        try
        {
            var result = Hasher.VerifyHashedPassword(FormatUser, stored, password);
            return result is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or CryptographicException)
        {
            return false;
        }
    }
}
