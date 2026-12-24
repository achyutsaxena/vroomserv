using Microsoft.AspNetCore.SignalR;
using Vroomserv.Server.Accounts;

namespace Vroomserv.Server;

/// <summary>A browser connected to <see cref="AppHub"/>.</summary>
/// <param name="Host">The host name that browser used, for the Join link.</param>
public record Viewer(string ConnectionId, CurrentUser User, string Host, Action Abort);

public class Connections
{
    private readonly Dictionary<string, Viewer> _viewers = [];

    public void Add(Viewer viewer)
    {
        lock (_viewers) _viewers[viewer.ConnectionId] = viewer;
    }

    public void Remove(string connectionId)
    {
        lock (_viewers) _viewers.Remove(connectionId);
    }

    public List<Viewer> All()
    {
        lock (_viewers) return [.. _viewers.Values];
    }

    public bool IsOnline(int userId) => All().Any(v => v.User.Id == userId);

    /// <summary>Ends a user's live connections, for example after a password reset.</summary>
    public void Drop(int userId)
    {
        foreach (var viewer in All().Where(v => v.User.Id == userId)) viewer.Abort();
    }
}

/// <summary>Server to browser only.</summary>
public class AppHub(Connections connections) : Hub
{
    public override Task OnConnectedAsync()
    {
        var context = Context;
        connections.Add(new Viewer(context.ConnectionId, CurrentUser.From(context.User!),
            context.GetHttpContext()!.Request.Host.Host, context.Abort));
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

public class Notifier(IHubContext<AppHub> hub)
{
    public Task EventsChanged() => hub.Clients.All.SendAsync("eventsChanged");
    public Task CatalogueChanged() => hub.Clients.All.SendAsync("catalogueChanged");
    public Task HelperChanged(object status) => hub.Clients.All.SendAsync("helperChanged", status);
    public Task RaceChanged(string connectionId, object status) =>
        hub.Clients.Client(connectionId).SendAsync("raceChanged", status);
}
