using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Data;

namespace Vroomserv.Server.Activity;

public class ActivityLog(IDbContextFactory<AppDb> dbs)
{
    public async Task AddAsync(string text)
    {
        await using var db = await dbs.CreateDbContextAsync();
        db.Activity.Add(new ActivityEntry { At = DateTime.UtcNow, Text = text });
        await db.SaveChangesAsync();
    }
}

public static class ActivityEndpoints
{
    public static void MapActivity(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/activity", async (IDbContextFactory<AppDb> dbs, int? limit) =>
        {
            await using var db = await dbs.CreateDbContextAsync();
            var entries = await db.Activity.OrderByDescending(a => a.Id).Take(Math.Clamp(limit ?? 50, 1, 500)).ToListAsync();
            return entries.Select(a => new { at = DateTime.SpecifyKind(a.At, DateTimeKind.Utc), text = a.Text });
        }).RequireAuthorization(Auth.AdminPolicy);
}
