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
using static ClinicApi.Api.HttpHelpers;

namespace ClinicApi.Security;

internal static class StaffAccountEndpoints
{
    public static RouteGroupBuilder MapStaffAccountEndpoints(this RouteGroupBuilder v1)
    {
        v1.MapGet("/staff/accounts", ListAsync)
            .Produces<PagedResponse<StaffAccountResponse>>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapPatch("/staff/accounts/{id:guid}", UpdateAsync)
            .Accepts<UpdateStaffAccountRequest>("application/json")
            .Produces<StaffAccountResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        v1.MapPost("/staff/accounts/{id:guid}/revoke-sessions", RevokeSessionsAsync)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequireAuthorization(ClinicAuth.StaffManagementPolicy);
        return v1;
    }

    private static async Task<IResult> ListAsync(
        HttpRequest request,
        ClinicReadDbContext db,
        CancellationToken ct)
    {
        if (!TryParsePagination(request, out var page, out var pageSize, 10))
            return Problem(400, "invalid_pagination", "page must be at least 1; pageSize must be between 1 and 100.");
        var query = db.Users.AsNoTracking()
            .Where(user => user.Role == ClinicAuth.StaffRole || user.Role == ClinicAuth.AdminRole);
        var total = await query.CountAsync(ct).WaitAsync(ct);
        var accounts = await query
            .OrderBy(user => user.DeactivatedAtUtc != null)
            .ThenBy(user => user.Email)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(user => new StaffAccountResponse(user.Id, user.Email, user.Role, user.DeactivatedAtUtc))
            .ToListAsync(ct)
            .WaitAsync(ct);
        return Results.Json(new PagedResponse<StaffAccountResponse>(accounts, page, pageSize, total), JsonOptions);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        UpdateStaffAccountRequest? parsed;
        try
        {
            parsed = await JsonSerializer.DeserializeAsync<UpdateStaffAccountRequest>(request.Body, JsonOptions, ct);
        }
        catch (JsonException)
        {
            parsed = null;
        }
        if (parsed is null || (parsed.Role is null && parsed.Active is null))
            return Problem(400, "invalid_body", "Body must contain role or active.");

        string? requestedRole = null;
        if (parsed.Role is not null)
        {
            requestedRole = parsed.Role.Trim().ToLowerInvariant();
            if (requestedRole is not (ClinicAuth.StaffRole or ClinicAuth.AdminRole))
                return Problem(400, "invalid_role", "role must be staff or admin.");
        }

        var account = await db.Users
            .SingleOrDefaultAsync(candidate =>
                candidate.Id == id &&
                (candidate.Role == ClinicAuth.StaffRole || candidate.Role == ClinicAuth.AdminRole), ct)
            .WaitAsync(ct);
        if (account is null)
            return Problem(404, "staff_account_not_found", "No staff or admin account with that id.");

        var previousRole = account.Role;
        var nextRole = requestedRole ?? account.Role;
        var wasActive = account.DeactivatedAtUtc is null;
        var nextActive = parsed.Active ?? wasActive;
        if (account.Role == ClinicAuth.AdminRole && (nextRole != ClinicAuth.AdminRole || !nextActive))
        {
            var activeAdmins = await db.Users.CountAsync(
                    candidate =>
                        candidate.Role == ClinicAuth.AdminRole &&
                        candidate.DeactivatedAtUtc == null, ct)
                .WaitAsync(ct);
            if (activeAdmins <= 1)
                return Problem(409, "last_admin", "At least one active admin account is required.");
        }

        if (nextRole == previousRole && nextActive == wasActive)
            return Results.Json(Response(account), JsonOptions);

        var now = clinicTime.UtcNow;
        DateTime? nextDeactivatedAtUtc = nextActive ? null : (account.DeactivatedAtUtc ?? now);
        await db.Users
            .Where(candidate => candidate.Id == account.Id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.Role, nextRole)
                .SetProperty(candidate => candidate.DeactivatedAtUtc, nextDeactivatedAtUtc)
                .SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1), ct)
            .WaitAsync(ct);
        AuditTrail.Add(
            db, request, user, now, "staff.account_updated", "ClinicUser", account.Id, null,
            new { role = nextRole, active = nextActive, previousRole });
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.Json(
            new StaffAccountResponse(account.Id, account.Email, nextRole, nextDeactivatedAtUtc),
            JsonOptions);
    }

    private static async Task<IResult> RevokeSessionsAsync(
        Guid id,
        HttpRequest request,
        ClaimsPrincipal user,
        ClinicDbContext db,
        ClinicTime clinicTime,
        CancellationToken ct)
    {
        var exists = await db.Users.AsNoTracking()
            .AnyAsync(candidate =>
                candidate.Id == id &&
                (candidate.Role == ClinicAuth.StaffRole || candidate.Role == ClinicAuth.AdminRole), ct)
            .WaitAsync(ct);
        if (!exists)
            return Problem(404, "staff_account_not_found", "No staff or admin account with that id.");
        await db.Users
            .Where(candidate => candidate.Id == id)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.TokenVersion, candidate => candidate.TokenVersion + 1), ct)
            .WaitAsync(ct);
        AuditTrail.Add(
            db, request, user, clinicTime.UtcNow, "staff.sessions_revoked", "ClinicUser", id, null);
        await db.SaveChangesAsync(ct).WaitAsync(ct);
        return Results.NoContent();
    }

    private static StaffAccountResponse Response(ClinicUser account) =>
        new(account.Id, account.Email, account.Role, account.DeactivatedAtUtc);
}
