using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Reservely.Auth.Api.Security;
using Reservely.Auth.Domain.Entities;
using Reservely.Auth.Infrastructure.Persistence;

namespace Reservely.Auth.Api.Features;

internal static class Accounts
{
    private sealed record Registration(string? FirstName, string? LastName, string? Email, string? Password);
    private sealed record Credentials(string? Email, string? Password);

    public static void MapAccounts(this RouteGroupBuilder group)
    {
        group.MapPost("/register", Register);
        group.MapPost("/login", Login);
        group.MapGet("/me", Me).RequireAuthorization();
    }

    private static async Task<IResult> Register(Registration input, HttpResponse response, UserManager<User> users,
        RefreshSessions sessions, AuthDbContext db, CancellationToken ct)
    {
        if (!ValidEmail(input.Email) || string.IsNullOrWhiteSpace(input.Password) ||
            string.IsNullOrWhiteSpace(input.FirstName) || input.FirstName.Length > 50 ||
            string.IsNullOrWhiteSpace(input.LastName) || input.LastName.Length > 50)
            return Results.BadRequest();

        var account = new User
        {
            FirstName = input.FirstName.Trim(),
            LastName = input.LastName.Trim(),
            Email = input.Email,
            UserName = input.Email
        };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        IdentityResult created;
        try
        {
            created = await users.CreateAsync(account, input.Password);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return Results.Conflict();
        }
        if (!created.Succeeded)
            return created.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName")
                ? Results.Conflict() : Results.BadRequest();
        if (!(await users.AddToRoleAsync(account, "User")).Succeeded)
            return Results.Problem();

        var result = await sessions.StartAsync(account, ct);
        if (result == null) return Results.Problem();
        await tx.CommitAsync(ct);
        return Sessions.Success(response, result);
    }

    private static async Task<IResult> Login(Credentials input, HttpResponse response, UserManager<User> users,
        RefreshSessions sessions, AuthDbContext db, CancellationToken ct)
    {
        if (!ValidEmail(input.Email) || string.IsNullOrWhiteSpace(input.Password))
            return Results.BadRequest();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var normalized = users.NormalizeEmail(input.Email);
        // Serialize failed-attempt counting and session creation with updates to this account.
        await db.Users.Where(u => u.NormalizedEmail == normalized)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AccessFailedCount, u => u.AccessFailedCount), ct);
        var user = await users.FindByEmailAsync(input.Email!);
        if (user == null || await users.IsLockedOutAsync(user)) return Results.Unauthorized();
        if (!await users.CheckPasswordAsync(user, input.Password))
        {
            if (!(await users.AccessFailedAsync(user)).Succeeded) return Results.Problem();
            await tx.CommitAsync(ct);
            return Results.Unauthorized();
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded) return Results.Problem();
        var result = await sessions.StartAsync(user, ct);
        if (result == null) return Results.Unauthorized();
        await tx.CommitAsync(ct);
        return Sessions.Success(response, result);
    }

    private static async Task<IResult> Me(HttpContext context, UserManager<User> users)
    {
        var user = await users.FindByIdAsync(context.User.FindFirst("sub")!.Value);
        return user == null ? Results.Unauthorized() : Results.Ok(UserInfo.From(user, (await users.GetRolesAsync(user)).ToArray()));
    }

    internal static bool ValidEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && new EmailAddressAttribute().IsValid(email);
}
