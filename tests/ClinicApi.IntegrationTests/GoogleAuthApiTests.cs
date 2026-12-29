using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class GoogleAuthApiTests : IClassFixture<ClinicApiFactory>
{
    private const string WebClientId = "web-client-id";
    private const string AndroidClientId = "android-client-id";
    private readonly ClinicApiFactory _factory;

    public GoogleAuthApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task GoogleSignIn_CreatesVerifiedPatientOnce_AndReturnsWorkingSession()
    {
        using var host = Host(googleSettings: null);
        using var client = host.CreateClient();
        var email = $"google-{Guid.NewGuid():N}@example.test";
        var subject = $"google-sub-{Guid.NewGuid():N}";
        var token = FakeGoogleToken.Create(
            subject, email, "Google Patient", WebClientId, DateTimeOffset.UtcNow.AddMinutes(5));

        var first = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = token });
        var second = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = token });

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var body = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ClinicAuth.PatientRole, body.GetProperty("role").GetString());
        var accessToken = body.GetProperty("token").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("refreshToken").GetString()));
        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/patients/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var me = await client.SendAsync(meRequest);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        var meBody = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(email, meBody.GetProperty("email").GetString());

        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Email == email);
        Assert.NotNull(user.EmailVerifiedAtUtc);
        Assert.Equal(ClinicAuth.PatientRole, user.Role);
        var login = await db.ExternalLogins.AsNoTracking().SingleAsync(row => row.UserId == user.Id);
        Assert.Equal("google", login.Provider);
        Assert.Equal(subject, login.ProviderSubject);
        Assert.True(await db.AuditLogs.AnyAsync(entry =>
            entry.Action == "auth.google_signin" && entry.PatientId == user.PatientId));
        Assert.Equal(1, await db.Patients.CountAsync(patient => patient.Email == email));
        Assert.Equal(1, await db.ExternalLogins.CountAsync(row => row.ProviderSubject == subject));
    }

    [Fact]
    public async Task GoogleSignIn_LinksExistingVerifiedAccount_ButNotUnverifiedAccount()
    {
        using var host = Host(googleSettings: null);
        using var client = host.CreateClient();
        var verifiedEmail = $"verified-{Guid.NewGuid():N}@example.test";
        var verifiedPatientId = ClinicId.New();
        var verifiedUserId = ClinicId.New();
        var unverifiedEmail = $"unverified-{Guid.NewGuid():N}@example.test";
        var unverifiedPatientId = ClinicId.New();
        var unverifiedUserId = ClinicId.New();
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            db.Patients.Add(new Patient(verifiedPatientId, "Existing Patient", verifiedEmail));
            var verifiedUser = new ClinicUser(
                verifiedUserId, verifiedEmail, ClinicAuth.PatientRole, verifiedPatientId,
                PasswordHasher.Hash("correct horse battery staple"))
            {
                EmailVerifiedAtUtc = DateTime.UtcNow.AddDays(-1),
            };
            db.Users.Add(verifiedUser);
            db.Patients.Add(new Patient(unverifiedPatientId, "Unverified Patient", unverifiedEmail));
            db.Users.Add(new ClinicUser(
                unverifiedUserId, unverifiedEmail, ClinicAuth.PatientRole, unverifiedPatientId,
                PasswordHasher.Hash("correct horse battery staple")));
            await db.SaveChangesAsync();
        }

        var linkedToken = FakeGoogleToken.Create(
            $"sub-{Guid.NewGuid():N}", verifiedEmail, "Existing Patient", WebClientId,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var linked = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = linkedToken });

        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var row = await db.ExternalLogins.AsNoTracking()
                .SingleAsync(login => login.UserId == verifiedUserId);
            Assert.Equal("google", row.Provider);
            Assert.StartsWith("sub-", row.ProviderSubject);
            Assert.Equal(1, await db.Users.CountAsync(user => user.Email == verifiedEmail));
        }

        var unverifiedToken = FakeGoogleToken.Create(
            $"sub-{Guid.NewGuid():N}", unverifiedEmail, "Unverified Patient", WebClientId,
            DateTimeOffset.UtcNow.AddMinutes(5));
        var rejected = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = unverifiedToken });

        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Equal("email_not_verified", await ProblemCode(rejected));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == unverifiedUserId);
            Assert.Null(user.EmailVerifiedAtUtc);
            Assert.False(await db.ExternalLogins.AnyAsync(login => login.UserId == unverifiedUserId));
        }
    }

    [Fact]
    public async Task GoogleSignIn_AcceptsAndroidAudience_AndRejectsBadTokens()
    {
        using var host = Host(googleSettings: null);
        using var client = host.CreateClient();
        var androidToken = FakeGoogleToken.Create(
            $"android-sub-{Guid.NewGuid():N}", $"android-{Guid.NewGuid():N}@example.test",
            "Android Patient", AndroidClientId, DateTimeOffset.UtcNow.AddMinutes(5));
        var android = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = androidToken });
        Assert.Equal(HttpStatusCode.OK, android.StatusCode);

        var wrongAudience = FakeGoogleToken.Create(
            "sub-1", "wrong-aud@example.test", "Wrong", "unknown-client", DateTimeOffset.UtcNow.AddMinutes(5));
        var unverified = FakeGoogleToken.Create(
            "sub-2", "unverified@example.test", "Unverified", WebClientId,
            DateTimeOffset.UtcNow.AddMinutes(5), emailVerified: false);
        var expired = FakeGoogleToken.Create(
            "sub-3", "expired@example.test", "Expired", WebClientId, DateTimeOffset.UtcNow.AddMinutes(-5));

        var missingBody = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = "" });
        var badAudience = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = wrongAudience });
        var badVerified = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = unverified });
        var badExpiry = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = expired });

        Assert.Equal(HttpStatusCode.BadRequest, missingBody.StatusCode);
        Assert.Equal("invalid_body", await ProblemCode(missingBody));
        Assert.Equal(HttpStatusCode.Unauthorized, badAudience.StatusCode);
        Assert.Equal("invalid_google_token", await ProblemCode(badAudience));
        Assert.Equal(HttpStatusCode.Unauthorized, badVerified.StatusCode);
        Assert.Equal("invalid_google_token", await ProblemCode(badVerified));
        Assert.Equal(HttpStatusCode.Unauthorized, badExpiry.StatusCode);
        Assert.Equal("invalid_google_token", await ProblemCode(badExpiry));
    }

    [Fact]
    public async Task GoogleSignIn_OverRateLimit_Returns429WithRetryAfter()
    {
        using var host = Host(new Dictionary<string, string?>
        {
            ["Auth:Google:LoginRateLimit:PermitLimit"] = "2",
            ["Auth:Google:LoginRateLimit:WindowSeconds"] = "60",
        });
        using var client = host.CreateClient();
        var subject = $"rate-{Guid.NewGuid():N}";
        var token = FakeGoogleToken.Create(
            subject, $"{subject}@example.test", "Rate Patient", WebClientId,
            DateTimeOffset.UtcNow.AddMinutes(5));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var allowed = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = token });
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        var limited = await client.PostAsJsonAsync("/v1/auth/google", new { idToken = token });

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("google_login_rate_limited", await ProblemCode(limited));
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(
        Dictionary<string, string?>? googleSettings)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Auth:Google:Mode"] = "fake",
            ["Auth:Google:WebClientId"] = WebClientId,
            ["Auth:Google:AndroidClientId"] = AndroidClientId,
        };
        if (googleSettings is not null)
            foreach (var (key, value) in googleSettings) settings[key] = value;
        return _factory.CreateHost("Testing", settings);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}
