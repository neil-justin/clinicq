using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.IntegrationTests;

public class StaffAccountApiTests : IClassFixture<ClinicApiFactory>
{
    private const string Password = "correct horse battery staple";
    private readonly ClinicApiFactory _factory;

    public StaffAccountApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Admin_ListsStaffAndAdminAccounts_AndUpdatesRoleActivityAndSessions()
    {
        var admin = await SeedAccountAsync($"team-admin-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        var staffEmail = $"team-staff-{Guid.NewGuid():N}@example.test";
        var staff = await SeedAccountAsync(staffEmail, ClinicAuth.StaffRole);
        using var client = _factory.CreateAdminClient(admin.Id);

        var list = await client.GetAsync("/v1/staff/accounts");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listBody = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(10, listBody.GetProperty("pageSize").GetInt32());
        Assert.Equal(1, listBody.GetProperty("page").GetInt32());
        var accounts = listBody.GetProperty("items").EnumerateArray().ToList();
        Assert.Contains(accounts, item => item.GetProperty("id").GetGuid() == admin.Id && item.GetProperty("isCurrentUser").GetBoolean());
        Assert.Contains(accounts, item => item.GetProperty("id").GetGuid() == staff.Id && item.GetProperty("role").GetString() == "staff" && !item.GetProperty("isCurrentUser").GetBoolean());
        Assert.DoesNotContain(accounts, item => item.GetProperty("role").GetString() == "patient");

        var promote = await client.PatchAsJsonAsync($"/v1/staff/accounts/{staff.Id}", new { role = "admin" });
        Assert.Equal(HttpStatusCode.OK, promote.StatusCode);
        Assert.Equal("admin", (await promote.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());

        var deactivate = await client.PatchAsJsonAsync($"/v1/staff/accounts/{staff.Id}", new { active = false });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        using var anonymous = _factory.CreateClient();
        var blockedLogin = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email = staffEmail, password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, blockedLogin.StatusCode);
        Assert.Equal("account_deactivated", await ProblemCode(blockedLogin));

        var reactivate = await client.PatchAsJsonAsync($"/v1/staff/accounts/{staff.Id}", new { active = true });
        Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
        var login = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email = staffEmail, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;

        var revoke = await client.PostAsync($"/v1/staff/accounts/{staff.Id}/revoke-sessions", null);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/bookings");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        var afterRevoke = await anonymous.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
    }

    [Fact]
    public async Task List_RejectsInvalidPagination()
    {
        var admin = await SeedAccountAsync($"page-admin-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        using var client = _factory.CreateAdminClient(admin.Id);

        var badPage = await client.GetAsync("/v1/staff/accounts?page=0");
        var badSize = await client.GetAsync("/v1/staff/accounts?pageSize=101");

        Assert.Equal(HttpStatusCode.BadRequest, badPage.StatusCode);
        Assert.Equal("invalid_pagination", await ProblemCode(badPage));
        Assert.Equal(HttpStatusCode.BadRequest, badSize.StatusCode);
        Assert.Equal("invalid_pagination", await ProblemCode(badSize));
    }

    [Fact]
    public async Task List_PlacesDeactivatedAccountsLast()
    {
        var admin = await SeedAccountAsync($"order-admin-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        var activeEmail = $"zz-active-{Guid.NewGuid():N}@example.test";
        var offEmail = $"aa-off-{Guid.NewGuid():N}@example.test";
        var active = await SeedAccountAsync(activeEmail, ClinicAuth.StaffRole);
        var off = await SeedAccountAsync(offEmail, ClinicAuth.StaffRole);
        using var client = _factory.CreateAdminClient(admin.Id);
        var deactivate = await client.PatchAsJsonAsync($"/v1/staff/accounts/{off.Id}", new { active = false });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        var list = await client.GetAsync("/v1/staff/accounts?pageSize=100");
        var items = (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().ToList();
        var activeIndex = items.FindIndex(item => item.GetProperty("id").GetGuid() == active.Id);
        var offIndex = items.FindIndex(item => item.GetProperty("id").GetGuid() == off.Id);

        Assert.True(activeIndex >= 0 && offIndex >= 0);
        Assert.True(activeIndex < offIndex);
        Assert.Equal(JsonValueKind.String, items[offIndex].GetProperty("deactivatedAtUtc").ValueKind);
    }

    [Fact]
    public async Task Admin_CannotDemoteOrDeactivateOwnAccount_WhenAnotherAdminExists()
    {
        var actor = await SeedAccountAsync($"self-actor-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        var other = await SeedAccountAsync($"self-other-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        using var client = _factory.CreateAdminClient(actor.Id);

        var demote = await client.PatchAsJsonAsync($"/v1/staff/accounts/{actor.Id}", new { role = "staff" });
        var deactivate = await client.PatchAsJsonAsync($"/v1/staff/accounts/{actor.Id}", new { active = false });

        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        Assert.Equal("self_account_change", await ProblemCode(demote));
        Assert.Equal(HttpStatusCode.Conflict, deactivate.StatusCode);
        Assert.Equal("self_account_change", await ProblemCode(deactivate));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var stored = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == actor.Id);
        Assert.Equal(ClinicAuth.AdminRole, stored.Role);
        Assert.Null(stored.DeactivatedAtUtc);
        Assert.True(await db.Users.AnyAsync(candidate => candidate.Id == other.Id && candidate.Role == ClinicAuth.AdminRole));
    }

    [Fact]
    public async Task LastActiveAdmin_CannotBeDeactivatedOrDemoted()
    {
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            await db.Users
                .Where(user => user.Role == ClinicAuth.AdminRole && user.DeactivatedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.DeactivatedAtUtc, DateTime.UtcNow));
        }
        var admin = await SeedAccountAsync($"last-admin-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        using var client = _factory.CreateAdminClient(admin.Id);

        var demote = await client.PatchAsJsonAsync($"/v1/staff/accounts/{admin.Id}", new { role = "staff" });
        var deactivate = await client.PatchAsJsonAsync($"/v1/staff/accounts/{admin.Id}", new { active = false });

        Assert.Equal(HttpStatusCode.Conflict, demote.StatusCode);
        Assert.Equal("last_admin", await ProblemCode(demote));
        Assert.Equal(HttpStatusCode.Conflict, deactivate.StatusCode);
        Assert.Equal("last_admin", await ProblemCode(deactivate));
    }

    [Fact]
    public async Task StaffAndPatient_CannotManageStaffAccounts()
    {
        var admin = await SeedAccountAsync($"perm-admin-{Guid.NewGuid():N}@example.test", ClinicAuth.AdminRole);
        await SeedAccountAsync($"perm-staff-{Guid.NewGuid():N}@example.test", ClinicAuth.StaffRole);
        using var anonymous = _factory.CreateClient();
        using var patient = _factory.CreateClient().AsPatient(Guid.NewGuid());
        using var staff = _factory.CreateClient().AsStaff();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/staff/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await patient.GetAsync("/v1/staff/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/v1/staff/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _factory.CreateAdminClient(admin.Id).GetAsync("/v1/staff/accounts")).StatusCode);
    }

    private async Task<SeededAccount> SeedAccountAsync(string email, string role)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var id = ClinicId.New();
        db.Users.Add(new ClinicUser(id, email, role, null, PasswordHasher.Hash(Password))
        {
            EmailVerifiedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return new SeededAccount(id, email);
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed record SeededAccount(Guid Id, string Email);
}
