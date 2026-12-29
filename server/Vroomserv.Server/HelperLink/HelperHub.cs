using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Events;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.HelperLink;

/// <summary>A user's own PC.</summary>
/// <param name="FilesLeft">Race files still to arrive.</param>
/// <param name="UpdateNeeded">An old Vroom Helper tried to connect.</param>
public record HelperStatus(bool Paired, bool Connected, bool UpdateNeeded, int CarCount, int TrackCount, int FilesLeft,
    DateTime? CatalogueUpdatedAt);

/// <summary>The Vroom Helper connections, one per user, and their tokens.</summary>
public class HelperConnection(IDbContextFactory<AppDb> dbs, IHubContext<HelperHub> hub, CatalogueStore catalogue,
    RaceFileStore raceFiles, Transfers transfers, PrepareSignal prepare, Notifier notifier)
{
    private readonly object _lock = new();
    private readonly Dictionary<int, HubCallerContext> _connections = [];
    private readonly HashSet<int> _outdated = [];
    private DateTime _filesNotified;

    public bool IsConnected(int userId)
    {
        lock (_lock) return _connections.ContainsKey(userId);
    }

    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Whose token this is, or null when it is nobody's.</summary>
    public async Task<int?> UserOfAsync(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = Hash(token);
        await using var db = await dbs.CreateDbContextAsync();
        return await db.HelperPairings.Where(p => p.TokenHash == hash).Select(p => (int?)p.UserId).FirstOrDefaultAsync();
    }

    public async Task<HelperStatus> StatusAsync(int userId)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var library = catalogue.Data.Libraries.GetValueOrDefault(userId);
        bool connected, updateNeeded;
        lock (_lock) (connected, updateNeeded) = (_connections.ContainsKey(userId), _outdated.Contains(userId));
        return new HelperStatus(await db.HelperPairings.AnyAsync(p => p.UserId == userId), connected, updateNeeded,
            library?.Cars.Count ?? 0, library?.Tracks.Count ?? 0,
            library is null ? 0 : raceFiles.Missing(library).Count, library?.UpdatedAt);
    }

    /// <summary>Tells browsers to ask again.</summary>
    public Task NotifyAsync() => notifier.HelperChanged();

    /// <summary>A first upload is hundreds of files, so browsers hear of it once a second, and at its end.</summary>
    public Task FileArrivedAsync(bool last)
    {
        lock (_lock)
        {
            if (!last && DateTime.UtcNow - _filesNotified < TimeSpan.FromSeconds(1)) return Task.CompletedTask;
            _filesNotified = DateTime.UtcNow;
        }
        return NotifyAsync();
    }

    public async Task UpdateNeededAsync(int userId)
    {
        bool news;
        lock (_lock) news = _outdated.Add(userId);
        if (news) await NotifyAsync();
    }

    /// <summary>A new connection replaces the user's old one.</summary>
    public Task ConnectedAsync(int userId, HubCallerContext context)
    {
        HubCallerContext? old;
        lock (_lock)
        {
            _connections.Remove(userId, out old);
            _connections[userId] = context;
            _outdated.Remove(userId);
        }
        if (old is not null)
        {
            old.Abort();
            transfers.FailWaiting(userId);
        }
        return NotifyAsync();
    }

    public Task DisconnectedAsync(int userId, string connectionId)
    {
        lock (_lock)
        {
            if (_connections.GetValueOrDefault(userId)?.ConnectionId != connectionId) return Task.CompletedTask;
            _connections.Remove(userId);
        }
        transfers.FailWaiting(userId);
        return NotifyAsync();
    }

    public async Task SendAsync(int userId, string method, object argument)
    {
        string id;
        lock (_lock) id = _connections.GetValueOrDefault(userId)?.ConnectionId ?? throw ApiException.HelperOff();
        await hub.Clients.Client(id).SendAsync(method, argument);
    }

    /// <summary>Best effort: the helper may already be gone.</summary>
    public async Task CancelAsync(int userId, string transferId)
    {
        try { await SendAsync(userId, HelperProtocol.CancelTransfer, transferId); }
        catch (Exception) { }
    }

    public void Drop(int userId)
    {
        HubCallerContext? old;
        lock (_lock)
        {
            _connections.Remove(userId, out old);
            _outdated.Remove(userId);
        }
        old?.Abort();
        transfers.FailWaiting(userId);
    }

    /// <summary>Revokes the user's token, drops the connection and removes the library.</summary>
    public async Task RevokeAsync(int userId)
    {
        await using (var db = await dbs.CreateDbContextAsync())
            await db.HelperPairings.Where(p => p.UserId == userId).ExecuteDeleteAsync();
        Drop(userId);
        catalogue.Remove(userId);
        await LibrariesChangedAsync();
    }

    public async Task LibrariesChangedAsync()
    {
        raceFiles.Cleanup();
        prepare.Wake();   // waiting events may be able to go on, or to say why they cannot
        await notifier.CatalogueChanged();
        await notifier.EventsChanged();
        await NotifyAsync();
    }
}

public class HelperHub(HelperConnection helper) : Hub
{
    public override Task OnConnectedAsync()
    {
        var user = Context.GetHttpContext()!.HelperUser();
        Context.Items[nameof(user)] = user;   // the request may be gone by the time it disconnects
        return helper.ConnectedAsync(user, Context);
    }

    public override Task OnDisconnectedAsync(Exception? exception) =>
        helper.DisconnectedAsync((int)Context.Items["user"]!, Context.ConnectionId);
}

public static class HelperRequest
{
    private const string UserItem = "vroomserv.helperUser";

    /// <summary>Whose helper is calling.</summary>
    public static int HelperUser(this HttpContext context) => (int)context.Items[UserItem]!;

    public static void SetHelperUser(this HttpContext context, int userId) => context.Items[UserItem] = userId;
}

/// <summary>
/// An old helper gets 426 on every helper route. Every route except pairing also needs the token; a bad one gets 401.
/// </summary>
public class HelperTokenMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, HelperConnection helper)
    {
        var path = context.Request.Path;
        var pairing = path.StartsWithSegments(HelperProtocol.PairPath);
        var guarded = path.StartsWithSegments(HelperProtocol.HubPath) ||
            path.StartsWithSegments(HelperProtocol.CataloguePath) ||
            path.StartsWithSegments(HelperProtocol.ThumbsPath.TrimEnd('/')) ||
            path.StartsWithSegments(HelperProtocol.RaceFilesPath.TrimEnd('/')) ||
            path.StartsWithSegments(HelperProtocol.TransfersPath.TrimEnd('/')) ||
            path.StartsWithSegments(HelperProtocol.RaceServerPath);
        if (pairing || guarded)
        {
            var user = await helper.UserOfAsync(context.Request.Headers[HelperProtocol.TokenHeader]);
            if (!int.TryParse(context.Request.Headers[HelperProtocol.VersionHeader], out var version) ||
                version < HelperProtocol.Version)
            {
                if (user is { } old) await helper.UpdateNeededAsync(old);
                await Refuse(context, 426, "This Vroom Helper is too old. Download the new one.");
                return;
            }
            if (guarded)
            {
                if (user is not { } id)
                {
                    await Refuse(context, 401, "Vroom Helper is not paired.");
                    return;
                }
                context.SetHelperUser(id);
            }
        }
        await next(context);
    }

    private static Task Refuse(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new ErrorBody(message));
    }
}
