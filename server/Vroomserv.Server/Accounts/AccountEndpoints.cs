using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Accounts;

public record LoginRequest(string? Username, string? Password);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public record NewUserRequest(string? Username);
public record Me(int Id, string Username, Role Role, bool MustChangePassword)
{
    public static Me Of(User u) => new(u.Id, u.Username, u.Role, u.MustChangePassword);
}
public record Sharing(bool Connected, int CarCount, int TrackCount);
public record UserView(int Id, string Username, Role Role, bool Online, DateTime? LastSeen, bool TemporaryPasswordPending,
    Sharing? Sharing);

public static class AccountEndpoints
{
    private const int MinPassword = 8;
    private static readonly Lazy<string> DummyHash = new(() =>
        new PasswordHasher<User>().HashPassword(null!, Guid.NewGuid().ToString()));

    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth");
        auth.MapPost("/login", Login);
        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();
        auth.MapGet("/me", (HttpContext context) => Me.Of(context.SignedInUser()!)).RequireAuthorization();
        auth.MapPost("/change-password", ChangePassword).RequireAuthorization();

        var users = app.MapGroup("/api/users").RequireAuthorization(Auth.AdminPolicy);
        users.MapGet("", List);
        users.MapPost("", Create);
        users.MapPost("/{id:int}/reset-password", Reset);
        users.MapDelete("/{id:int}", Delete);
    }

    private static async Task<Me> Login(LoginRequest request, HttpContext context, IDbContextFactory<AppDb> dbs,
        PasswordHasher<User> hasher, LoginThrottle throttle)
    {
        var name = request.Username?.Trim() ?? "";
        var address = "ip:" + context.Connection.RemoteIpAddress;
        var account = address + " " + name.ToLowerInvariant();
        throttle.Check(account, 5);
        throttle.Check(address, 20);

        await using var db = await dbs.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == name);
        // Verify something even for an unknown name, so both cases take the same time.
        var subject = user ?? new User { Username = name, PasswordHash = DummyHash.Value };
        var result = hasher.VerifyHashedPassword(subject, subject.PasswordHash, request.Password ?? "");
        if (user is null || result == PasswordVerificationResult.Failed)
        {
            throttle.Fail(account);
            throttle.Fail(address);
            throw new ApiException(401, "Wrong username or password.");
        }

        throttle.Succeed(account);
        await Auth.SignInAsync(context, user);
        return Me.Of(user);
    }

    private static async Task<Me> ChangePassword(ChangePasswordRequest request, HttpContext context,
        IDbContextFactory<AppDb> dbs, PasswordHasher<User> hasher, LoginThrottle throttle, Connections connections)
    {
        var id = context.SignedInUser()!.Id;
        var key = "change:" + id;
        throttle.Check(key, 5);
        await using var db = await dbs.CreateDbContextAsync();
        var user = await db.Users.SingleAsync(u => u.Id == id);
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "") ==
            PasswordVerificationResult.Failed)
        {
            throttle.Fail(key);
            throw ApiException.BadRequest("The current password is wrong.");
        }
        var password = request.NewPassword ?? "";
        if (password.Length is < MinPassword or > 200)
            throw ApiException.BadRequest($"The new password needs at least {MinPassword} characters.");
        if (password == request.CurrentPassword)
            throw ApiException.BadRequest("Choose a password that is different from the current one.");

        user.PasswordHash = hasher.HashPassword(user, password);
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync();
        connections.Drop(id);
        await Auth.SignInAsync(context, user);
        return Me.Of(user);
    }

    private static async Task<List<UserView>> List(IDbContextFactory<AppDb> dbs, Connections connections,
        HelperConnection helper, CatalogueStore catalogue)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var users = await db.Users.OrderBy(u => u.Username).ToListAsync();
        var paired = (await db.HelperPairings.Select(p => p.UserId).ToListAsync()).ToHashSet();
        var libraries = catalogue.Data.Libraries;
        return users.Select(u => View(u, connections, !paired.Contains(u.Id) ? null : new Sharing(
            helper.IsConnected(u.Id), libraries.GetValueOrDefault(u.Id)?.Cars.Count ?? 0,
            libraries.GetValueOrDefault(u.Id)?.Tracks.Count ?? 0))).ToList();
    }

    private static UserView View(User u, Connections connections, Sharing? sharing = null) => new(u.Id, u.Username, u.Role,
        connections.IsOnline(u.Id) || DateTime.UtcNow - u.LastSeen < TimeSpan.FromMinutes(2),
        u.LastSeen is { } seen ? DateTime.SpecifyKind(seen, DateTimeKind.Utc) : null,
        u.MustChangePassword, sharing);

    private static async Task<IResult> Create(NewUserRequest request, HttpContext context,
        IDbContextFactory<AppDb> dbs, PasswordHasher<User> hasher, Connections connections, ActivityLog activity)
    {
        var name = request.Username?.Trim() ?? "";
        if (name.Length is 0 or > 32 || name.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '-')))
            throw ApiException.BadRequest("Use 1 to 32 letters, numbers, spaces, dots, dashes or underscores.");

        await using var db = await dbs.CreateDbContextAsync();
        if (await db.Users.AnyAsync(u => u.Username == name))
            throw ApiException.Conflict("That username is already used.");

        var password = TemporaryPassword();
        var user = new User { Username = name, PasswordHash = "", Role = Role.Driver, MustChangePassword = true };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        await activity.AddAsync($"{context.SignedInUser()!.Username} added the account {name}.");
        return Results.Ok(new { user = View(user, connections), temporaryPassword = password });
    }

    private static async Task<IResult> Reset(int id, HttpContext context, IDbContextFactory<AppDb> dbs,
        PasswordHasher<User> hasher, Connections connections, ActivityLog activity)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id)
            ?? throw ApiException.NotFound("That account does not exist.");
        var password = TemporaryPassword();
        user.PasswordHash = hasher.HashPassword(user, password);
        user.MustChangePassword = true;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync();
        connections.Drop(id);
        await activity.AddAsync($"{context.SignedInUser()!.Username} reset the password of {user.Username}.");
        return Results.Ok(new { temporaryPassword = password });
    }

    private static async Task<IResult> Delete(int id, HttpContext context, IDbContextFactory<AppDb> dbs,
        Connections connections, ActivityLog activity, HelperConnection helper)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id)
            ?? throw ApiException.NotFound("That account does not exist.");
        if (user.Role == Role.Admin) throw ApiException.BadRequest("The admin cannot be removed.");
        db.Users.Remove(user);
        await db.SaveChangesAsync();
        connections.Drop(id);
        await helper.RevokeAsync(id);   // also tells browsers that events and the catalogue changed
        await activity.AddAsync($"{context.SignedInUser()!.Username} removed the account {user.Username}.");
        return Results.NoContent();
    }

    /// <summary>12 characters without look-alikes such as 0/O and 1/l.</summary>
    private static string TemporaryPassword() =>
        RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);
}
