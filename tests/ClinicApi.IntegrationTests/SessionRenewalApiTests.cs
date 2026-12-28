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

public class SessionRenewalApiTests : IClassFixture<ClinicApiFactory>
{
    private readonly ClinicApiFactory _factory;

    public SessionRenewalApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Login_ReturnsRefreshToken_AndRefreshRotatesOnceThenReplayRevokesFamily()
    {
        var seeded = await SeedVerifiedPatientAsync($"renew-{Guid.NewGuid():N}@example.test");
        var client = _factory.CreateClient();
        const string password = "correct horse battery staple";

        var login = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        var accessToken = loginBody.GetProperty("token").GetString()!;
        var refreshToken = loginBody.GetProperty("refreshToken").GetString()!;
        var accessExpires = loginBody.GetProperty("expiresAtUtc").GetDateTime();
        var refreshExpires = loginBody.GetProperty("refreshTokenExpiresAtUtc").GetDateTime();
        Assert.InRange(accessExpires, DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow.AddMinutes(16));
        Assert.InRange(refreshExpires, DateTime.UtcNow.AddDays(29), DateTime.UtcNow.AddDays(31));
        Assert.Equal(ClinicAuth.PatientRole, loginBody.GetProperty("role").GetString());
        Assert.False(string.IsNullOrWhiteSpace(refreshToken));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var stored = await db.RefreshTokens.AsNoTracking().SingleAsync(candidate => candidate.UserId == seeded.UserId);
            Assert.Equal(AccountTokens.Hash(refreshToken), stored.TokenHash);
            Assert.NotEqual(refreshToken, stored.TokenHash);
            Assert.Null(stored.ConsumedAtUtc);
            Assert.Null(stored.RevokedAtUtc);
        }

        var refreshed = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken });

        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var refreshedBody = await refreshed.Content.ReadFromJsonAsync<JsonElement>();
        var newAccessToken = refreshedBody.GetProperty("token").GetString()!;
        var newRefreshToken = refreshedBody.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(accessToken, newAccessToken);
        Assert.NotEqual(refreshToken, newRefreshToken);
        Guid familyId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var rows = await db.RefreshTokens.AsNoTracking()
                .Where(candidate => candidate.UserId == seeded.UserId)
                .OrderBy(candidate => candidate.CreatedAtUtc)
                .ToListAsync();
            Assert.Equal(2, rows.Count);
            Assert.NotNull(rows[0].ConsumedAtUtc);
            Assert.Null(rows[1].ConsumedAtUtc);
            Assert.Equal(rows[0].FamilyId, rows[1].FamilyId);
            familyId = rows[0].FamilyId;
        }
        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/v1/patients/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", newAccessToken);
        var me = await client.SendAsync(meRequest);
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.Equal(seeded.PatientId, (await me.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());

        var replay = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken });
        var afterReplay = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken = newRefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(replay));
        Assert.Equal(HttpStatusCode.Unauthorized, afterReplay.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(afterReplay));
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var family = await db.RefreshTokens.AsNoTracking()
                .Where(candidate => candidate.FamilyId == familyId)
                .ToListAsync();
            Assert.Equal(2, family.Count);
            Assert.All(family, row => Assert.NotNull(row.RevokedAtUtc));
        }
    }

    [Fact]
    public async Task Refresh_UnknownOrExpiredTokenIsRejected()
    {
        var seeded = await SeedVerifiedPatientAsync($"expired-{Guid.NewGuid():N}@example.test");
        var client = _factory.CreateClient();
        const string password = "correct horse battery staple";

        var unknown = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken = "not-a-real-token" });
        var missing = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken = "" });
        var login = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var refreshToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken").GetString()!;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.RefreshTokens
                .Where(candidate => candidate.TokenHash == AccountTokens.Hash(refreshToken))
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var expired = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(unknown));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("invalid_body", await ProblemCode(missing));
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(expired));
    }

    [Fact]
    public async Task Revoke_RevokesAccessAndAllRefreshSessionsForUser()
    {
        var seeded = await SeedVerifiedPatientAsync($"revoke-{Guid.NewGuid():N}@example.test");
        var client = _factory.CreateClient();
        const string password = "correct horse battery staple";
        var firstLogin = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password });
        var secondLogin = await client.PostAsJsonAsync("/v1/auth/token", new { email = seeded.Email, password });
        var firstBody = await firstLogin.Content.ReadFromJsonAsync<JsonElement>();
        var secondBody = await secondLogin.Content.ReadFromJsonAsync<JsonElement>();
        var firstAccess = firstBody.GetProperty("token").GetString()!;
        var firstRefresh = firstBody.GetProperty("refreshToken").GetString()!;
        var secondRefresh = secondBody.GetProperty("refreshToken").GetString()!;

        using var revokeRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/revoke");
        revokeRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", firstAccess);
        var revoke = await client.SendAsync(revokeRequest);
        var refreshFirst = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken = firstRefresh });
        var refreshSecond = await client.PostAsJsonAsync("/v1/auth/refresh", new { refreshToken = secondRefresh });

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refreshFirst.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(refreshFirst));
        Assert.Equal(HttpStatusCode.Unauthorized, refreshSecond.StatusCode);
        Assert.Equal("invalid_refresh_token", await ProblemCode(refreshSecond));
    }

    private async Task<Seeded> SeedVerifiedPatientAsync(string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var patientId = ClinicId.New();
        var userId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, "Renewal Patient", email));
        db.Users.Add(new ClinicUser(
            userId, email, ClinicAuth.PatientRole, patientId, PasswordHasher.Hash("correct horse battery staple"))
        {
            EmailVerifiedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return new Seeded(patientId, userId, email);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record Seeded(Guid PatientId, Guid UserId, string Email);
}
