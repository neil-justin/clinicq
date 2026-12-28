using System.Net;
using System.Net.Http.Headers;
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

public class PasswordResetApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public PasswordResetApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task ForgotPassword_SendsSingleUseLink_AndResetChangesPasswordAndRevokesOldTokens()
    {
        var seeded = await SeedVerifiedPatientAsync("reset@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();
        const string oldPassword = "correct horse battery staple";
        const string newPassword = "a brand new correct horse phrase";
        var loginBefore = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password = oldPassword });
        Assert.Equal(HttpStatusCode.OK, loginBefore.StatusCode);
        var loginBeforeBody = await loginBefore.Content.ReadFromJsonAsync<JsonElement>();
        var oldToken = loginBeforeBody.GetProperty("token").GetString()!;
        var oldRefreshToken = loginBeforeBody.GetProperty("refreshToken").GetString()!;

        var forgot = await client.PostAsJsonAsync("/v1/auth/forgot-password", new { email = seeded.Email.ToUpperInvariant() });

        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        Assert.Equal("reset_requested", (await forgot.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString());
        var notification = Assert.Single(sender.AccountNotifications);
        Assert.Equal(AccountTokens.ResetPasswordPurpose, notification.Purpose);
        Assert.Equal(seeded.Email, notification.Email);
        var token = TokenFromLink(notification.Link, "reset-password");
        Assert.NotNull(token);

        var reset = await client.PostAsJsonAsync("/v1/auth/reset-password", new { token, newPassword });
        var replay = await client.PostAsJsonAsync("/v1/auth/reset-password", new { token, newPassword = "another correct horse phrase" });

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_reset_token", await ProblemCode(replay));
        var oldPasswordLogin = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password = oldPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordLogin.StatusCode);
        Assert.Equal("invalid_credentials", await ProblemCode(oldPasswordLogin));
        var newPasswordLogin = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password = newPassword });
        Assert.Equal(HttpStatusCode.OK, newPasswordLogin.StatusCode);
        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/patients/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oldToken);
        var oldTokenAttempt = await client.SendAsync(meRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, oldTokenAttempt.StatusCode);
        Assert.Equal("unauthenticated", await ProblemCode(oldTokenAttempt));
        var oldRefreshAttempt = await client.PostAsJsonAsync(
            "/v1/auth/refresh", new { refreshToken = oldRefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, oldRefreshAttempt.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(oldRefreshAttempt));
    }

    [Fact]
    public async Task ForgotPassword_UnknownEmailStillAnswersAccepted_AndSendsNothing()
    {
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/v1/auth/forgot-password", new { email = $"missing-{Guid.NewGuid():N}@example.test" });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("reset_requested", (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString());
        Assert.Empty(sender.AccountNotifications);
    }

    [Fact]
    public async Task ResetPassword_RejectsExpiredTokenAndShortPassword()
    {
        var seeded = await SeedVerifiedPatientAsync($"expired-reset-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var client = host.CreateClient();
        var forgot = await client.PostAsJsonAsync("/v1/auth/forgot-password", new { email = seeded.Email });
        Assert.Equal(HttpStatusCode.Accepted, forgot.StatusCode);
        var token = TokenFromLink(Assert.Single(sender.AccountNotifications).Link, "reset-password")!;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.AccountTokens
                .Where(candidate => candidate.TokenHash == AccountTokens.Hash(token))
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var expired = await client.PostAsJsonAsync(
            "/v1/auth/reset-password", new { token, newPassword = "a brand new correct horse phrase" });
        var shortPassword = await client.PostAsJsonAsync(
            "/v1/auth/reset-password", new { token, newPassword = "short" });

        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal("invalid_reset_token", await ProblemCode(expired));
        Assert.Equal(HttpStatusCode.BadRequest, shortPassword.StatusCode);
        Assert.Equal("invalid_password", await ProblemCode(shortPassword));
    }

    [Fact]
    public async Task ForgotPassword_OverRateLimit_Returns429WithRetryAfter()
    {
        var seeded = await SeedVerifiedPatientAsync($"limited-reset-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = _factory.CreateHost("Testing", new Dictionary<string, string?>
        {
            ["Auth:PasswordResetRateLimit:PermitLimit"] = "1",
            ["Auth:PasswordResetRateLimit:WindowSeconds"] = "60",
        }, services =>
        {
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(sender);
        });
        using var client = host.CreateClient();

        var first = await client.PostAsJsonAsync("/v1/auth/forgot-password", new { email = seeded.Email });
        var second = await client.PostAsJsonAsync("/v1/auth/forgot-password", new { email = seeded.Email });

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal("password_reset_rate_limited", await ProblemCode(second));
        Assert.True(second.Headers.RetryAfter?.Delta > TimeSpan.Zero);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(RecordingSender sender) =>
        _factory.CreateHost("Testing", configureServices: services =>
        {
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(sender);
        });

    private async Task<Seeded> SeedVerifiedPatientAsync(string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var patientId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, "Reset Patient", email));
        db.Users.Add(new ClinicUser(
            ClinicId.New(), email, ClinicAuth.PatientRole, patientId, PasswordHasher.Hash("correct horse battery staple"))
        {
            EmailVerifiedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return new Seeded(email);
    }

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

    private sealed record Seeded(string Email);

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
