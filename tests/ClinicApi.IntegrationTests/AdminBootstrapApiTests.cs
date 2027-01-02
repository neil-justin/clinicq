using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class AdminBootstrapApiTests : IClassFixture<ClinicApiFactory>
{
    private const string Password = "correct horse battery staple";
    private readonly ClinicApiFactory _factory;

    public AdminBootstrapApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Bootstrap_CreatesVerifiedAdminThatCanSignInWithAuditRow()
    {
        var email = $"bootstrap-{Guid.NewGuid():N}@example.test";
        Guid userId;
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            userId = await AdminBootstrap.CreateAdminAsync(
                db, $"  {email.ToUpperInvariant()} ", Password, "staging");
        }

        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == userId);
            Assert.Equal(email, user.Email);
            Assert.Equal(ClinicAuth.AdminRole, user.Role);
            Assert.Null(user.PatientId);
            Assert.NotNull(user.EmailVerifiedAtUtc);
            Assert.StartsWith("AQAAAA", user.PasswordHash);
            var audit = await db.AuditLogs.AsNoTracking().SingleAsync(
                entry => entry.ResourceId == userId && entry.Action == "admin.bootstrap_created");
            Assert.Equal("system", audit.ActorRole);
            Assert.Equal("ClinicUser", audit.ResourceType);
            Assert.Contains("staging", audit.Details);
            Assert.True(await AdminBootstrap.EmailExistsAsync(db, email));
            await Assert.ThrowsAsync<AdminBootstrapException>(() =>
                AdminBootstrap.CreateAdminAsync(db, email, Password, "staging"));
        }

        using var anonymous = _factory.CreateClient();
        var login = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(
            ClinicAuth.AdminRole,
            (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
    }
}
