using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.HelperLink;

public record HelperStatus(bool Connected, bool Paired, int CarCount, int TrackCount, DateTime? CatalogueUpdatedAt,
    bool RaceServerReady);

/// <summary>The one Vroom Helper connection and its token.</summary>
public class HelperConnection(IDbContextFactory<AppDb> dbs, IHubContext<HelperHub> hub, CatalogueStore catalogue,
    Transfers transfers, Notifier notifier, AppOptions options)
{
    private readonly object _lock = new();
    private HubCallerContext? _current;
    private bool _catalogueReceived;
    private int _generation;

    public bool Connected
    {
        get { lock (_lock) return _current is not null; }
    }

    /// <summary>Connected, and its catalogue has arrived since it connected.</summary>
    public bool ReadyForWork
    {
        get { lock (_lock) return _current is not null && _catalogueReceived; }
    }

    /// <summary>Changes whenever the connection is lost or replaced.</summary>
    public int Generation
    {
        get { lock (_lock) return _generation; }
    }

    public void CatalogueReceived()
    {
        lock (_lock) _catalogueReceived = true;
    }

    private HubCallerContext? Replace(HubCallerContext? next)
    {
        var old = _current;
        _current = next;
        _catalogueReceived = false;
        _generation++;
        return old;
    }

    public static string Hash(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task<bool> IsTokenValidAsync(string? token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        var hash = Hash(token);
        await using var db = await dbs.CreateDbContextAsync();
        return await db.HelperPairings.AnyAsync(p => p.TokenHash == hash);
    }

    public async Task<HelperStatus> StatusAsync()
    {
        await using var db = await dbs.CreateDbContextAsync();
        var data = catalogue.Data;
        return new HelperStatus(Connected, await db.HelperPairings.AnyAsync(), data.Cars.Count, data.Tracks.Count,
            data.UpdatedAt, options.RaceServerFile is not null);
    }

    public async Task NotifyAsync() => await notifier.HelperChanged(await StatusAsync());

    /// <summary>A new connection replaces the old one.</summary>
    public Task ConnectedAsync(HubCallerContext context)
    {
        HubCallerContext? old;
        lock (_lock) old = Replace(context);
        old?.Abort();
        return NotifyAsync();
    }

    public Task DisconnectedAsync(string connectionId)
    {
        lock (_lock)
        {
            if (_current?.ConnectionId != connectionId) return Task.CompletedTask;
            Replace(null);
        }
        transfers.FailWaiting();
        return NotifyAsync();
    }

    public async Task SendAsync(string method, object argument)
    {
        string id;
        lock (_lock) id = _current?.ConnectionId ?? throw ApiException.HelperOff();
        await hub.Clients.Client(id).SendAsync(method, argument);
    }

    /// <summary>Best effort: the helper may already be gone.</summary>
    public async Task CancelAsync(string transferId)
    {
        try { await SendAsync(HelperProtocol.CancelTransfer, transferId); }
        catch (Exception) { }
    }

    /// <summary>Revokes the token and drops the connection.</summary>
    public async Task RevokeAsync()
    {
        await using (var db = await dbs.CreateDbContextAsync())
            await db.HelperPairings.ExecuteDeleteAsync();
        HubCallerContext? current;
        lock (_lock) current = Replace(null);
        current?.Abort();
        transfers.FailWaiting();
        await NotifyAsync();
    }
}

public class HelperHub(HelperConnection helper) : Hub
{
    public override Task OnConnectedAsync() => helper.ConnectedAsync(Context);

    public override Task OnDisconnectedAsync(Exception? exception) => helper.DisconnectedAsync(Context.ConnectionId);
}

/// <summary>Every helper route except pairing needs the token; a bad one gets 401.</summary>
public class HelperTokenMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, HelperConnection helper)
    {
        var path = context.Request.Path;
        var guarded = path.StartsWithSegments(HelperProtocol.HubPath) ||
            path.StartsWithSegments(HelperProtocol.CataloguePath) ||
            path.StartsWithSegments(HelperProtocol.ThumbsPath.TrimEnd('/')) ||
            path.StartsWithSegments(HelperProtocol.TransfersPath.TrimEnd('/')) ||
            path.StartsWithSegments(HelperProtocol.RaceServerPath);
        if (guarded && !await helper.IsTokenValidAsync(context.Request.Headers[HelperProtocol.TokenHeader]))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new ErrorBody("Vroom Helper is not paired."));
            return;
        }
        await next(context);
    }
}
