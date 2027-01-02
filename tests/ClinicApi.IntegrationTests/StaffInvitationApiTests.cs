using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Security;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ClinicApi.IntegrationTests;

public class StaffInvitationApiTests : IClassFixture<ClinicApiFactory>
{
    private const string Password = "correct horse battery staple";
    private readonly ClinicApiFactory _factory;

    public StaffInvitationApiTests(ClinicApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Admin_InvitesStaff_AndAcceptCreatesVerifiedStaffAccount()
    {
        var adminId = await SeedAdminAsync($"invite-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"new.staff-{Guid.NewGuid():N}@example.test";

        var invite = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "staff" });

        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var inviteBody = await invite.Content.ReadFromJsonAsync<JsonElement>();
        var invitationId = inviteBody.GetProperty("id").GetGuid();
        Assert.Equal(email, inviteBody.GetProperty("email").GetString());
        Assert.Equal("staff", inviteBody.GetProperty("role").GetString());
        var notification = Assert.Single(sender.AccountNotifications);
        Assert.Equal(AccountTokens.StaffInvitePurpose, notification.Purpose);
        var token = TokenFromLink(notification.Link);

        var list = await admin.GetAsync("/v1/staff/invitations");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var listBody = await list.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(10, listBody.GetProperty("pageSize").GetInt32());
        var listed = listBody.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == invitationId);
        Assert.Equal("staff", listed.GetProperty("role").GetString());

        using var anonymous = host.CreateClient();
        var accept = await anonymous.PostAsJsonAsync(
            "/v1/auth/accept-invite", new { token, name = "New Staff", password = Password });

        Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
        Assert.Equal(
            "account_created",
            (await accept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        using (var scope = _factory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Email == email);
            Assert.Equal(ClinicAuth.StaffRole, user.Role);
            Assert.Null(user.PatientId);
            Assert.NotNull(user.EmailVerifiedAtUtc);
            var invitation = await db.StaffInvitations.AsNoTracking().SingleAsync(candidate => candidate.Id == invitationId);
            Assert.NotNull(invitation.ConsumedAtUtc);
            var audit = await db.AuditLogs.AsNoTracking()
                .Where(entry => entry.ResourceId == invitationId || entry.ResourceId == user.Id)
                .ToListAsync();
            Assert.Contains(audit, entry => entry.Action == "staff.invitation_sent" && entry.ActorRole == ClinicAuth.AdminRole);
            Assert.Contains(audit, entry => entry.Action == "staff.invitation_accepted" && entry.ActorRole == ClinicAuth.StaffRole);
        }

        var login = await anonymous.PostAsJsonAsync("/v1/auth/token", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(
            ClinicAuth.StaffRole,
            (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("role").GetString());
    }

    [Fact]
    public async Task Admin_InvitesCoAdmin_AndAcceptCreatesAdminRole()
    {
        var adminId = await SeedAdminAsync($"coadmin-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"coadmin-{Guid.NewGuid():N}@example.test";
        var invite = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "admin" });
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var token = TokenFromLink(Assert.Single(sender.AccountNotifications).Link);

        using var anonymous = host.CreateClient();
        var accept = await anonymous.PostAsJsonAsync(
            "/v1/auth/accept-invite", new { token, name = "Co Admin", password = Password });

        Assert.Equal(HttpStatusCode.Created, accept.StatusCode);
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var user = await db.Users.AsNoTracking().SingleAsync(candidate => candidate.Email == email);
        Assert.Equal(ClinicAuth.AdminRole, user.Role);
        Assert.Null(user.PatientId);
    }

    [Fact]
    public async Task Admin_ResendRotatesToken_SoOldLinkFailsAndNewLinkWorks()
    {
        var adminId = await SeedAdminAsync($"resend-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"resend-{Guid.NewGuid():N}@example.test";
        var invite = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "staff" });
        var invitationId = (await invite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var oldToken = TokenFromLink(Assert.Single(sender.AccountNotifications).Link);

        var resend = await admin.PostAsync($"/v1/staff/invitations/{invitationId}/resend", null);

        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(2, sender.AccountNotifications.Count);
        var newToken = TokenFromLink(sender.AccountNotifications[1].Link);
        using var anonymous = host.CreateClient();
        var oldAttempt = await anonymous.PostAsJsonAsync(
            "/v1/auth/accept-invite", new { token = oldToken, name = "Old Link", password = Password });
        var newAttempt = await anonymous.PostAsJsonAsync(
            "/v1/auth/accept-invite", new { token = newToken, name = "New Link", password = Password });

        Assert.Equal(HttpStatusCode.BadRequest, oldAttempt.StatusCode);
        Assert.Equal("invalid_invitation_token", await ProblemCode(oldAttempt));
        Assert.Equal(HttpStatusCode.Created, newAttempt.StatusCode);
    }

    [Fact]
    public async Task Admin_RevokeBlocksAccept_AndRemovesInvitationFromPendingList()
    {
        var adminId = await SeedAdminAsync($"revoke-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"revoke-{Guid.NewGuid():N}@example.test";
        var invite = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "staff" });
        var invitationId = (await invite.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var token = TokenFromLink(Assert.Single(sender.AccountNotifications).Link);

        var revoke = await admin.DeleteAsync($"/v1/staff/invitations/{invitationId}");
        var list = await admin.GetAsync("/v1/staff/invitations");
        using var anonymous = host.CreateClient();
        var accept = await anonymous.PostAsJsonAsync(
            "/v1/auth/accept-invite", new { token, name = "Revoked", password = Password });

        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.DoesNotContain(
            (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == invitationId);
        Assert.Equal(HttpStatusCode.BadRequest, accept.StatusCode);
        Assert.Equal("invalid_invitation_token", await ProblemCode(accept));
    }

    [Fact]
    public async Task Invite_RejectsExistingAccountAndPendingDuplicate()
    {
        var adminId = await SeedAdminAsync($"duplicate-admin-{Guid.NewGuid():N}@example.test");
        var existingEmail = $"existing-{Guid.NewGuid():N}@example.test";
        await SeedPatientAsync(existingEmail);
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var newEmail = $"duplicate-{Guid.NewGuid():N}@example.test";

        var existingAttempt = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email = existingEmail, role = "staff" });
        var first = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email = newEmail, role = "staff" });
        var duplicate = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email = newEmail, role = "staff" });

        Assert.Equal(HttpStatusCode.Conflict, existingAttempt.StatusCode);
        Assert.Equal("email_taken", await ProblemCode(existingAttempt));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("invitation_exists", await ProblemCode(duplicate));
        Assert.Single(sender.AccountNotifications);
    }

    [Fact]
    public async Task Signup_IsBlockedForPendingInviteEmail()
    {
        var adminId = await SeedAdminAsync($"signup-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"reserved-{Guid.NewGuid():N}@example.test";
        await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "staff" });

        using var anonymous = host.CreateClient();
        var signup = await anonymous.PostAsJsonAsync(
            "/v1/auth/signup", new { name = "Should Not Exist", email, password = Password });

        Assert.Equal(HttpStatusCode.Conflict, signup.StatusCode);
        Assert.Equal("email_taken", await ProblemCode(signup));
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        Assert.False(await db.Users.AnyAsync(user => user.Email == email));
        Assert.False(await db.Patients.AnyAsync(patient => patient.Email == email));
    }

    [Fact]
    public async Task List_RejectsInvalidPagination()
    {
        var adminId = await SeedAdminAsync($"page-admin-{Guid.NewGuid():N}@example.test");
        using var host = Host(new RecordingSender());
        using var admin = host.CreateClient().AsAdmin(adminId);

        var badPage = await admin.GetAsync("/v1/staff/invitations?page=0");
        var badSize = await admin.GetAsync("/v1/staff/invitations?pageSize=101");

        Assert.Equal(HttpStatusCode.BadRequest, badPage.StatusCode);
        Assert.Equal("invalid_pagination", await ProblemCode(badPage));
        Assert.Equal(HttpStatusCode.BadRequest, badSize.StatusCode);
        Assert.Equal("invalid_pagination", await ProblemCode(badSize));
    }

    [Fact]
    public async Task OnlyAdmin_CanManageInvitations()
    {
        var adminId = await SeedAdminAsync($"permission-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender();
        using var host = Host(sender);
        using var anonymous = host.CreateClient();
        using var patient = host.CreateClient().AsPatient(Guid.NewGuid());
        using var staff = host.CreateClient().AsStaff();
        using var admin = host.CreateClient().AsAdmin(adminId);

        var anonymousAttempt = await anonymous.GetAsync("/v1/staff/invitations");
        var patientAttempt = await patient.GetAsync("/v1/staff/invitations");
        var staffAttempt = await staff.PostAsJsonAsync(
            "/v1/staff/invitations", new { email = $"blocked-{Guid.NewGuid():N}@example.test", role = "staff" });
        var adminAttempt = await admin.GetAsync("/v1/staff/invitations");

        Assert.Equal(HttpStatusCode.Unauthorized, anonymousAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, patientAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, staffAttempt.StatusCode);
        Assert.Equal(HttpStatusCode.OK, adminAttempt.StatusCode);
    }

    [Fact]
    public async Task Invite_WhenEmailSendFails_KeepsPendingInviteAndResendSucceeds()
    {
        var adminId = await SeedAdminAsync($"mail-admin-{Guid.NewGuid():N}@example.test");
        var sender = new RecordingSender { FailAccount = true };
        using var host = Host(sender);
        using var admin = host.CreateClient().AsAdmin(adminId);
        var email = $"mail-fail-{Guid.NewGuid():N}@example.test";

        var invite = await admin.PostAsJsonAsync("/v1/staff/invitations", new { email, role = "staff" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, invite.StatusCode);
        Assert.Equal("invitation_email_failed", await ProblemCode(invite));
        var list = await admin.GetAsync("/v1/staff/invitations");
        Assert.Contains(
            (await list.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("email").GetString() == email);
        sender.FailAccount = false;
        var invitation = await LockInvitationAsync(email);

        var resend = await admin.PostAsync($"/v1/staff/invitations/{invitation}/resend", null);

        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Single(sender.AccountNotifications);
    }

    private WebApplicationFactory<Program> Host(RecordingSender sender) =>
        _factory.CreateHost("Testing", configureServices: services =>
        {
            services.RemoveAll<INotificationSender>();
            services.AddSingleton<INotificationSender>(sender);
        });

    private async Task<Guid> SeedAdminAsync(string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var id = ClinicId.New();
        db.Users.Add(new ClinicUser(id, email, ClinicAuth.AdminRole, null, PasswordHasher.Hash(Password))
        {
            EmailVerifiedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task SeedPatientAsync(string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        var patientId = ClinicId.New();
        db.Patients.Add(new Patient(patientId, "Existing Patient", email));
        db.Users.Add(new ClinicUser(ClinicId.New(), email, ClinicAuth.PatientRole, patientId, PasswordHasher.Hash(Password))
        {
            EmailVerifiedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> LockInvitationAsync(string email)
    {
        using var scope = _factory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ClinicDbContext>();
        return await db.StaffInvitations.AsNoTracking()
            .Where(invitation => invitation.Email == email)
            .Select(invitation => invitation.Id)
            .SingleAsync();
    }

    private static string TokenFromLink(string link)
    {
        var uri = new Uri(link);
        Assert.EndsWith("/accept-invite", uri.AbsolutePath);
        return uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == "token")
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .Single();
    }

    private static async Task<string?> ProblemCode(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private sealed class RecordingSender : INotificationSender
    {
        public List<AccountNotification> AccountNotifications { get; } = [];

        public bool FailAccount { get; set; }

        public Task SendAsync(WaitlistNotification notification, CancellationToken ct) => Task.CompletedTask;

        public Task SendAccountAsync(AccountNotification notification, CancellationToken ct)
        {
            if (FailAccount)
                throw new HttpRequestException("email provider unavailable");
            AccountNotifications.Add(notification);
            return Task.CompletedTask;
        }
    }
}
