using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClinicApi.Security;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ClinicApi.Tests;

public class GoogleTokenVerifierTests
{
    private const string Audience = "web-client-id";
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ValidToken_VerifiesIdentity_AndCachesJwks()
    {
        using var rsa = RSA.Create(2048);
        var jwks = Jwks(rsa, "key-1");
        var requests = 0;
        var verifier = Verifier(jwks, () => requests++);
        var token = Token(rsa, "key-1", "google-sub", "ana@example.test", emailVerified: true);

        var first = await verifier.VerifyAsync(token, CancellationToken.None);
        var second = await verifier.VerifyAsync(token, CancellationToken.None);

        Assert.Equal("google-sub", first.Subject);
        Assert.Equal("ana@example.test", first.Email);
        Assert.Equal("Ana Cruz", first.Name);
        Assert.Equal("google-sub", second.Subject);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task InvalidAudienceExpiredOrUnverifiedToken_IsRejected()
    {
        using var rsa = RSA.Create(2048);
        var jwks = Jwks(rsa, "key-1");
        var verifier = Verifier(jwks);
        var wrongAudience = Token(rsa, "key-1", "sub-1", "a@example.test", audience: "other-client");
        var expired = Token(rsa, "key-1", "sub-2", "b@example.test", expires: Now.AddMinutes(-10));
        var unverified = Token(rsa, "key-1", "sub-3", "c@example.test", emailVerified: false);
        var wrongIssuer = Token(rsa, "key-1", "sub-4", "d@example.test", issuer: "https://evil.example");

        foreach (var token in new[] { wrongAudience, expired, unverified, wrongIssuer })
        {
            await Assert.ThrowsAsync<GoogleTokenException>(() => verifier.VerifyAsync(token, CancellationToken.None));
        }
    }

    [Fact]
    public async Task UnknownSigningKey_ForcesOneJwksRefreshAndAcceptsRotatedKey()
    {
        using var oldKey = RSA.Create(2048);
        using var newKey = RSA.Create(2048);
        var responses = new Queue<string>([Jwks(oldKey, "old-key"), Jwks(newKey, "new-key")]);
        var requests = 0;
        var verifier = Verifier(() => responses.Dequeue(), () => requests++);
        var initial = Token(oldKey, "old-key", "sub-1", "a@example.test");
        var rotated = Token(newKey, "new-key", "sub-2", "b@example.test");

        await verifier.VerifyAsync(initial, CancellationToken.None);
        var identity = await verifier.VerifyAsync(rotated, CancellationToken.None);

        Assert.Equal("sub-2", identity.Subject);
        Assert.Equal(2, requests);
    }

    [Fact]
    public async Task TransientJwksFailure_RetriesOnce()
    {
        using var rsa = RSA.Create(2048);
        var attempts = 0;
        var verifier = Verifier(
            () =>
            {
                attempts++;
                return attempts == 1 ? throw new HttpRequestException("temporary") : Jwks(rsa, "key-1");
            });
        var token = Token(rsa, "key-1", "sub-1", "a@example.test");

        var identity = await verifier.VerifyAsync(token, CancellationToken.None);

        Assert.Equal("sub-1", identity.Subject);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task UnavailableJwks_ReportsUnavailable()
    {
        var verifier = Verifier(() => throw new HttpRequestException("down"));
        var token = Token(RSA.Create(2048), "key-1", "sub-1", "a@example.test");

        await Assert.ThrowsAsync<GoogleVerificationUnavailableException>(
            () => verifier.VerifyAsync(token, CancellationToken.None));
    }

    [Fact]
    public async Task FakeVerifier_AcceptsSignedInFakeToken_AndRejectsExpiredOrWrongAudience()
    {
        var options = new GoogleAuthOptions
        {
            Mode = "fake",
            WebClientId = Audience,
            AndroidClientId = "android-client-id",
        };
        var verifier = new FakeGoogleTokenVerifier(options, new FixedTime(Now));
        var valid = FakeGoogleToken.Create(
            "sub-fake", "Ana@Example.Test", "Ana Cruz", "android-client-id", Now.AddMinutes(5));
        var expired = FakeGoogleToken.Create(
            "sub-fake", "ana@example.test", "Ana Cruz", Audience, Now.AddMinutes(-1));
        var wrongAudience = FakeGoogleToken.Create(
            "sub-fake", "ana@example.test", "Ana Cruz", "unknown-client", Now.AddMinutes(5));

        var identity = await verifier.VerifyAsync(valid, CancellationToken.None);

        Assert.Equal("sub-fake", identity.Subject);
        Assert.Equal("ana@example.test", identity.Email);
        await Assert.ThrowsAsync<GoogleTokenException>(() => verifier.VerifyAsync(expired, CancellationToken.None));
        await Assert.ThrowsAsync<GoogleTokenException>(() => verifier.VerifyAsync(wrongAudience, CancellationToken.None));
    }

    private static GoogleJwksTokenVerifier Verifier(string jwks, Action? onRequest = null) =>
        Verifier(() => jwks, onRequest);

    private static GoogleJwksTokenVerifier Verifier(Func<string> jwks, Action? onRequest = null)
    {
        var handler = new StubHandler(jwks, onRequest);
        var options = new GoogleAuthOptions
        {
            Mode = "google",
            WebClientId = Audience,
            JwksUrl = "https://www.googleapis.com/oauth2/v3/certs",
            TimeoutMs = 500,
            RetryDelayMs = 1,
        };
        return new GoogleJwksTokenVerifier(
            new HttpClient(handler), options, new FixedTime(Now));
    }

    private static string Jwks(RSA rsa, string keyId)
    {
        var parameters = rsa.ExportParameters(false);
        var payload = JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    use = "sig",
                    alg = "RS256",
                    kid = keyId,
                    n = Base64UrlEncoder.Encode(parameters.Modulus!),
                    e = Base64UrlEncoder.Encode(parameters.Exponent!),
                },
            },
        });
        return payload;
    }

    private static string Token(
        RSA rsa,
        string keyId,
        string subject,
        string email,
        bool emailVerified = true,
        string audience = Audience,
        string issuer = "https://accounts.google.com",
        DateTimeOffset? expires = null)
    {
        var expiresAt = expires ?? Now.AddMinutes(10);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = Now.UtcDateTime,
            NotBefore = Now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Subject = new ClaimsIdentity(new[]
            {
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("email_verified", emailVerified ? "true" : "false"),
                new Claim("name", "Ana Cruz"),
            }),
            SigningCredentials = new SigningCredentials(
                new RsaSecurityKey(rsa) { KeyId = keyId }, SecurityAlgorithms.RsaSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed class StubHandler(Func<string> jwks, Action? onRequest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onRequest?.Invoke();
            var body = jwks();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
