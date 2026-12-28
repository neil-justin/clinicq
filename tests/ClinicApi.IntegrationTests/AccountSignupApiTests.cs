using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using ClinicApi.Waitlist;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClinicApi.IntegrationTests;

public class AccountSignupApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public AccountSignupApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Signup_CreatesUnverifiedPatient_SendsVerificationLink_AndLoginWaitsForVerification()
    {
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();
        var email = $"signup-{Guid.NewGuid():N}@example.test";
        const string password = "correct horse battery staple";

        var signup = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "New Patient", email = email.ToUpperInvariant(), password });

        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        Assert.Equal("verification_sent", (await signup.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString());
        var notification = Assert.Single(sender.AccountNotifications);
        Assert.Equal(AccountTokens.VerifyEmailPurpose, notification.Purpose);
        Assert.Equal(email, notification.Email);
        Assert.Equal("New Patient", notification.DisplayName);
        var token = TokenFromLink(notification.Link, "verify-email");
        Assert.NotNull(token);
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Email == email);
            Assert.Null(user.EmailVerifiedAtUtc);
            Assert.Equal(ClinicAuth.PatientRole, user.Role);
            var patient = await db.Patients.AsNoTracking().SingleAsync(candidate => candidate.Id == user.PatientId);
            Assert.Equal("New Patient", patient.Name);
            Assert.Equal(email, patient.Email);
            var storedToken = await db.AccountTokens.AsNoTracking().SingleAsync(candidate => candidate.UserId == user.Id);
            Assert.Equal(AccountTokens.VerifyEmailPurpose, storedToken.Purpose);
            Assert.Equal(AccountTokens.Hash(token!), storedToken.TokenHash);
            Assert.NotEqual(token, storedToken.TokenHash);
        }

        var beforeVerify = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.Forbidden, beforeVerify.StatusCode);
        Assert.Equal("email_not_verified", await ProblemCode(beforeVerify));

        var verify = await client.PostAsJsonAsync("/v1/auth/verify-email", new { token });
        var replay = await client.PostAsJsonAsync("/v1/auth/verify-email", new { token });

        Assert.Equal(HttpStatusCode.NoContent, verify.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_verification_token", await ProblemCode(replay));
        var login = await client.PostAsJsonAsync("/v1/auth/token", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ClinicAuth.PatientRole, loginBody.GetProperty("role").GetString());

        var duplicate = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Second", email = email.ToUpperInvariant(), password });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("email_taken", await ProblemCode(duplicate));
    }

    [Fact]
    public async Task VerifyEmail_ExpiredTokenIsRejected()
    {
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();
        var email = $"expired-{Guid.NewGuid():N}@example.test";
        var signup = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Expired Patient", email, password = "correct horse battery staple" });
        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        var token = TokenFromLink(Assert.Single(sender.AccountNotifications).Link, "verify-email")!;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.AccountTokens
                .Where(candidate => candidate.TokenHash == AccountTokens.Hash(token))
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var verify = await client.PostAsJsonAsync("/v1/auth/verify-email", new { token });

        Assert.Equal(HttpStatusCode.BadRequest, verify.StatusCode);
        Assert.Equal("invalid_verification_token", await ProblemCode(verify));
    }

    [Fact]
    public async Task ResendVerification_InvalidatesPreviousLink_AndWorksOnce()
    {
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();
        var email = $"resend-{Guid.NewGuid():N}@example.test";
        var signup = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Resend Patient", email, password = "correct horse battery staple" });
        Assert.Equal(HttpStatusCode.Accepted, signup.StatusCode);
        var firstToken = TokenFromLink(Assert.Single(sender.AccountNotifications).Link, "verify-email")!;

        var resend = await client.PostAsJsonAsync("/v1/auth/resend-verification", new { email = email.ToUpperInvariant() });

        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Equal(2, sender.AccountNotifications.Count);
        var secondToken = TokenFromLink(sender.AccountNotifications[1].Link, "verify-email")!;
        var oldVerify = await client.PostAsJsonAsync("/v1/auth/verify-email", new { token = firstToken });
        var newVerify = await client.PostAsJsonAsync("/v1/auth/verify-email", new { token = secondToken });
        Assert.Equal(HttpStatusCode.BadRequest, oldVerify.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, newVerify.StatusCode);
    }

    [Fact]
    public async Task Signup_RejectsInvalidInputWithProblemCodes()
    {
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();

        var invalidEmail = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Bad", email = "not-an-email", password = "correct horse battery staple" });
        var shortPassword = await client.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Bad", email = $"short-{Guid.NewGuid():N}@example.test", password = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, invalidEmail.StatusCode);
        Assert.Equal("invalid_email", await ProblemCode(invalidEmail));
        Assert.Equal(HttpStatusCode.BadRequest, shortPassword.StatusCode);
        Assert.Equal("invalid_password", await ProblemCode(shortPassword));
        Assert.Empty(sender.AccountNotifications);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(RecordingSender sender) =>
        _factory.CreateHost("Testing", configureServices: services =>
        {
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(sender);
        });

    private static string? TokenFromLink(string link, string path)
    {
        var uri = new Uri(link);
        if (!uri.AbsolutePath.EndsWith($"/{path}", StringComparison.Ordinal))
            return null;
        return uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == "token")
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .SingleOrDefault();
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed class RecordingSender : INotificationSender
    {
        public List<AccountNotification> AccountNotifications { get; } = [];

        public Task SendAsync(WaitlistNotification notification, CancellationToken ct) => Task.CompletedTask;

        public Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
        {
            AccountNotifications.Add(notification);
            return Task.CompletedTask;
        }
    }
}
