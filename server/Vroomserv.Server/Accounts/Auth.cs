using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Data;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Accounts;

/// <summary>The signed-in user of a request or hub connection.</summary>
public record CurrentUser(int Id, string Name, bool IsAdmin)
{
    public static CurrentUser From(ClaimsPrincipal principal) => new(
        int.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
        principal.FindFirstValue(ClaimTypes.Name)!,
        principal.IsInRole(nameof(Role.Admin)));
}

public static class Auth
{
    public const string AdminPolicy = "admin";
    private const string StampClaim = "stamp";
    private const string UserItem = "vroomserv.user";

    public static void AddVroomservAuth(this IServiceCollection services, AppOptions options)
    {
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataPath, "keys")))
            .SetApplicationName("vroomserv");
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
        {
            cookie.Cookie.Name = "vroomserv";
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // plain http on a private network
            cookie.ExpireTimeSpan = TimeSpan.FromDays(30);
            cookie.SlidingExpiration = true;
            cookie.Events.OnRedirectToLogin = c => Refuse(c.HttpContext, 401, "Sign in first.");
            cookie.Events.OnRedirectToAccessDenied = c => Refuse(c.HttpContext, 403, "Only the admin can do that.");
            cookie.Events.OnValidatePrincipal = Validate;
        });
        services.AddAuthorization(auth => auth.AddPolicy(AdminPolicy, p => p.RequireRole(nameof(Role.Admin))));
        services.AddSingleton<PasswordHasher<User>>();
    }

    private static Task Refuse(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new ErrorBody(message));
    }

    /// <summary>Checked on every request, so a reset or removed account is signed out at once.</summary>
    private static async Task Validate(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDb>>().CreateDbContextAsync();
        var id = CurrentUser.From(context.Principal!).Id;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id);
        if (user is null || user.SecurityStamp != context.Principal!.FindFirstValue(StampClaim))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync();
            return;
        }

        if (user.LastSeen is null || DateTime.UtcNow - user.LastSeen > TimeSpan.FromMinutes(1))
        {
            user.LastSeen = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        context.HttpContext.Items[UserItem] = user;
    }

    public static User? SignedInUser(this HttpContext context) => context.Items[UserItem] as User;

    public static Task SignInAsync(HttpContext context, User user)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(StampClaim, user.SecurityStamp),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        return context.SignInAsync(new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = true });
    }
}

/// <summary>A temporary password opens nothing except the screen that replaces it.</summary>
public class PasswordChangeMiddleware(RequestDelegate next)
{
    private static readonly string[] Allowed =
        ["/api/auth/me", "/api/auth/logout", "/api/auth/change-password", "/api/auth/login", "/api/branding"];

    public Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (context.SignedInUser() is { MustChangePassword: true } &&
            (path.StartsWithSegments("/api") || path.StartsWithSegments("/hubs/app")) &&
            (!Allowed.Contains(path.Value, StringComparer.OrdinalIgnoreCase) ||
                path.StartsWithSegments("/api/branding") && !HttpMethods.IsGet(context.Request.Method)))
            throw new ApiException(403, "Choose a new password first.", "mustChangePassword");
        return next(context);
    }
}

public static class FirstAdmin
{
    public static async Task CreateAsync(AppDb db, AppOptions options)
    {
        if (await db.Users.AnyAsync()) return;
        if (string.IsNullOrEmpty(options.SetupPassword))
            throw new InvalidOperationException(
                "There are no accounts yet. Set Vroomserv__SetupPassword (a one-time password for the admin) and start again.");

        var admin = new User
        {
            Username = string.IsNullOrWhiteSpace(options.AdminName) ? "admin" : options.AdminName.Trim(),
            PasswordHash = "",
            Role = Role.Admin,
            MustChangePassword = true,
        };
        admin.PasswordHash = new PasswordHasher<User>().HashPassword(admin, options.SetupPassword);
        db.Users.Add(admin);
        await db.SaveChangesAsync();
    }
}

/// <summary>Counts failed attempts, to slow down guessing.</summary>
public class LoginThrottle
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, (int Count, DateTime Since)> _failures = [];

    public void Check(string key, int limit)
    {
        lock (_failures)
        {
            if (_failures.TryGetValue(key, out var f) && f.Count >= limit && DateTime.UtcNow - f.Since < Window)
                throw new ApiException(429, "Too many attempts. Wait a few minutes and try again.");
        }
    }

    public void Fail(string key)
    {
        lock (_failures)
        {
            if (_failures.Count > 1000)
                foreach (var old in _failures.Where(f => DateTime.UtcNow - f.Value.Since >= Window).Select(f => f.Key).ToList())
                    _failures.Remove(old);
            var f = _failures.GetValueOrDefault(key);
            _failures[key] = DateTime.UtcNow - f.Since < Window ? (f.Count + 1, f.Since) : (1, DateTime.UtcNow);
        }
    }

    public void Succeed(string key)
    {
        lock (_failures) _failures.Remove(key);
    }
}
