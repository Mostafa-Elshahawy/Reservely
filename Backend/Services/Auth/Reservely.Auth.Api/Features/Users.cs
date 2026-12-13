using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Api.Security;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;

namespace Reservely.Auth.Api.Features;

internal static class Users
{
    private sealed record RoleChange(string? UserEmail, string? UserRole);

    public static void MapUsers(this WebApplication app)
    {
        var group = app.MapGroup("/api/users").RequireAuthorization(policy => policy.RequireRole("Admin"));
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var users = http.RequestServices.GetRequiredService<UserManager<User>>();
            var admin = await users.FindByIdAsync(http.User.FindFirst("sub")!.Value);
            if (admin == null || !await users.IsInRoleAsync(admin, "Admin"))
                return Results.Forbid();
            return await next(context);
        });
        group.MapGet("/users", List);
        group.MapPost("/assignRole", ChangeRole);
        group.MapDelete("/unassignRole", ChangeRole);
    }

    private static async Task<IResult> List(AuthDbContext db, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Select(u => new UserInfo(
            u.Id, u.FirstName, u.LastName, u.FullName, u.Email,
            (from link in db.UserRoles
             join role in db.Roles on link.RoleId equals role.Id
             where link.UserId == u.Id
             select role.Name!).ToArray())).ToListAsync(ct);
        return Results.Ok(users);
    }

    private static async Task<IResult> ChangeRole([FromBody] RoleChange change, HttpRequest request, UserManager<User> users,
        AuthDbContext db, RefreshSessions sessions, CancellationToken ct)
    {
        if (!Accounts.ValidEmail(change.UserEmail) || change.UserRole is not ("Admin" or "User"))
            return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var user = await users.FindByEmailAsync(change.UserEmail!);
        if (user == null) return Results.NotFound();
        var assign = HttpMethods.IsPost(request.Method);
        if (await users.IsInRoleAsync(user, change.UserRole) == assign) return Results.NoContent();
        var result = assign ? await users.AddToRoleAsync(user, change.UserRole)
            : await users.RemoveFromRoleAsync(user, change.UserRole);
        if (!result.Succeeded) return Results.Conflict();
        await sessions.RevokeAllAsync(user.Id, ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
