using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using ClinicApi.Platform;
using ClinicApi.Slots;
using ClinicApi.Waitlist;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Security;

internal static class StaffInvitationEndpoints
{
    public static RouteGroupBuilder MapStaffInvitationEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/staff/invitations", ListAsync)
            .Produces<PagedResponse<StaffInvitationResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapPost("/staff/invitations", InviteAsync)
            .Accepts<InviteStaffRequest>("application/json")
            .Produces<StaffInvitationResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapPost("/staff/invitations/{id:guid}/resend", ResendAsync)
            .Produces<StaffInvitationResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapDelete("/staff/invitations/{id:guid}", RevokeAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapPost("/auth/accept-invite", AcceptAsync)
            .Accepts<AcceptInvitationRequest>("application/json")
            .Produces<AccountActionResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return v1;
    }

    private static async Task<IResult> ListAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out _))
            return Problem(401, "unauthenticated", "Send a valid bearer token.");
        if (!TryParsePagination(request, out var page, out var pageSize, 10))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.StaffInvitations.AsNoTracking()
            .Where(invitation => invitation.ConsumedAtUtc == null && invitation.RevokedAtUtc == null);
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var items = await query
            .OrderByDescending(invitation => invitation.CreatedAtUtc)
            .ThenByDescending(invitation => invitation.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(invitation => new StaffInvitationResponse(
                invitation.Id,
                invitation.Email,
                invitation.Role,
                invitation.CreatedAtUtc,
                invitation.ExpiresAtUtc))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(new PagedResponse<StaffInvitationResponse>(items, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> InviteAsync(
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        INotificationSender sender,
        IConfiguration configuration,
        CancellationToken ct)
    {
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var adminId))
            return Problem(401, "unauthenticated", "Send a valid bearer token.");
        InviteStaffRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<InviteStaffRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null)
            return Problem(400, "invalid_body", "Body must contain email and role.");
        if (!AccountEndpoints.TryNormalizeEmail(parsed.Email, out var email))
            return Problem(400, "invalid_email", "email must be a valid address.");
        var role = parsed.Role?.Trim().ToLowerInvariant();
        if (role is not (ClinicAuth.StaffRole or ClinicAuth.AdminRole))
            return Problem(400, "invalid_role", "role must be staff or admin.");

        var now = clinicTime.UtcNow;
        if (await db.Users.AnyAsync(candidate => candidate.Email == email, ct).WaitAsync(ct))
            return Problem(409, "email_taken", "An account with that email already exists.");
        if (await db.StaffInvitations.AnyAsync(
                invitation => invitation.Email == email &&
                    invitation.ConsumedAtUtc == null &&
                    invitation.RevokedAtUtc == null &&
                    invitation.ExpiresAtUtc > now, ct)
            .WaitAsync(ct))
            return Problem(409, "invitation_exists", "A pending invitation already exists for that email.");

        var (rawToken, tokenHash) = AccountTokens.Create();
        var invitation = new StaffInvitation(
            ClinicId.New(),
            email,
            role,
            tokenHash,
            adminId,
            now,
            now.AddHours(InvitationLifetimeHours(configuration)));
        db.StaffInvitations.Add(invitation);
        AuditTrail.Add(
            db, request, user, now, "staff.invitation_sent", "StaffInvitation", invitation.Id, null,
            new { role });
        await db.SaveChangesAsync(ct).WaitAsync(ct);

        if (!await SendInvitationAsync(sender, configuration, invitation, rawToken, ct))
            return Problem(
                503, "invitation_email_failed",
                "The invitation was saved, but the email could not be sent. Use resend.");
        return Results.Json(Response(invitation), JsonOptions, statusCode: 201);
    }

    private static async Task<IResult> ResendAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        INotificationSender sender,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var invitation = await db.StaffInvitations.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
            .WaitAsync(ct);
        if (invitation is null)
            return Problem(404, "invitation_not_found", "No invitation with that id.");
        if (invitation.ConsumedAtUtc is not null || invitation.RevokedAtUtc is not null)
            return Problem(409, "invitation_closed", "That invitation is no longer pending.");

        var now = clinicTime.UtcNow;
        var expiresAtUtc = now.AddHours(InvitationLifetimeHours(configuration));
        var (rawToken, tokenHash) = AccountTokens.Create();
        var updatedRows = await db.StaffInvitations
            .Where(candidate => candidate.Id == id && candidate.ConsumedAtUtc == null && candidate.RevokedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.TokenHash, tokenHash)
                .SetProperty(candidate => candidate.ExpiresAtUtc, expiresAtUtc), ct)
            .WaitAsync(ct);
        if (updatedRows == 0)
            return Problem(409, "invitation_closed", "That invitation is no longer pending.");
        AuditTrail.Add(
            db, request, user, now, "staff.invitation_resent", "StaffInvitation", invitation.Id, null,
            new { role = invitation.Role });
        await db.SaveChangesAsync(ct).WaitAsync(ct);

        var updated = invitation with { ExpiresAtUtc = expiresAtUtc };
        if (!await SendInvitationAsync(sender, configuration, updated, rawToken, ct))
            return Problem(
                503, "invitation_email_failed",
                "The invitation was updated, but the email could not be sent. Try resend again.");
        return Results.Json(Response(updated), JsonOptions);
    }

    private static async Task<IResult> RevokeAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var invitation = await db.StaffInvitations
            .SingleOrDefaultAsync(candidate => candidate.Id == id, ct)
            .WaitAsync(ct);
        if (invitation is null)
            return Problem(404, "invitation_not_found", "No invitation with that id.");
        if (invitation.ConsumedAtUtc is not null)
            return Problem(409, "invitation_closed", "That invitation was already accepted.");
        if (invitation.RevokedAtUtc is not null)
            return Results.NoContent();

        var now = clinicTime.UtcNow;
        invitation.RevokedAtUtc = now;
        AuditTrail.Add(
            db, request, user, now, "staff.invitation_revoked", "StaffInvitation", invitation.Id, null,
            new { role = invitation.Role });
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> AcceptAsync(
        HttpRequest request,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        AcceptInvitationRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<AcceptInvitationRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null)
            return Problem(400, "invalid_body", "Body must contain token, name and password.");
        if (string.IsNullOrWhiteSpace(parsed.Token))
            return Problem(400, "invalid_invitation_token", "The invitation link is invalid or has expired.");
        var name = parsed.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
            return Problem(400, "invalid_body", "name must be between 1 and 200 characters.");
        var passwordError = AccountEndpoints.ValidatePassword(parsed.Password);
        if (passwordError is not null)
            return passwordError;

        var tokenHash = AccountTokens.Hash(parsed.Token.Trim());
        var now = clinicTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct).WaitAsync(ct);
        var invitation = await db.StaffInvitations.AsNoTracking()
            .SingleOrDefaultAsync(candidate =>
                candidate.TokenHash == tokenHash &&
                candidate.ConsumedAtUtc == null &&
                candidate.RevokedAtUtc == null &&
                candidate.ExpiresAtUtc > now, ct)
            .WaitAsync(ct);
        if (invitation is null)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_invitation_token", "The invitation link is invalid or has expired.");
        }
        if (await db.Users.AnyAsync(candidate => candidate.Email == invitation.Email, ct).WaitAsync(ct))
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(409, "email_taken", "An account with that email already exists.");
        }

        var consumed = await db.StaffInvitations
            .Where(candidate =>
                candidate.Id == invitation.Id &&
                candidate.ConsumedAtUtc == null &&
                candidate.RevokedAtUtc == null &&
                candidate.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ConsumedAtUtc, now), ct)
            .WaitAsync(ct);
        if (consumed == 0)
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(400, "invalid_invitation_token", "The invitation link is invalid or has expired.");
        }

        var userId = ClinicId.New();
        db.Users.Add(new ClinicUser(
            userId, invitation.Email, invitation.Role, null, PasswordHasher.Hash(parsed.Password!))
        {
            EmailVerifiedAtUtc = now,
        });
        AuditTrail.AddSystem(
            db, request, now, invitation.Role, "staff.invitation_accepted", "ClinicUser", userId, null,
            new { role = invitation.Role });
        try
        {
            await db.SaveChangesAsync(ct).WaitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" } violation &&
                  violation.ConstraintName == "IX_Users_Email")
        {
            await transaction.RollbackAsync(ct).WaitAsync(ct);
            return Problem(409, "email_taken", "An account with that email already exists.");
        }
        await transaction.CommitAsync(ct).WaitAsync(ct);
        return Results.Json(new AccountActionResponse("account_created"), JsonOptions, statusCode: 201);
    }

    private static int InvitationLifetimeHours(IConfiguration configuration) =>
        Math.Max(1, configuration.GetValue("Auth:InvitationTokenHours", 168));

    private static StaffInvitationResponse Response(StaffInvitation invitation) =>
        new(invitation.Id, invitation.Email, invitation.Role, invitation.CreatedAtUtc, invitation.ExpiresAtUtc);

    private static async Task<bool> SendInvitationAsync(
        INotificationSender sender,
        IConfiguration configuration,
        StaffInvitation invitation,
        string rawToken,
        CancellationToken ct)
    {
        try
        {
            await sender.SendAccountAsync(
                new AccountNotification(
                    invitation.Id,
                    invitation.Email,
                    "Clinicq team",
                    AccountTokens.StaffInvitePurpose,
                    AccountEndpoints.Link(configuration, "accept-invite", rawToken)),
                ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
