using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Vroomserv.Server.Events;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Racing;

namespace Vroomserv.Server.Tests;

/// <summary>A signed-in browser.</summary>
public class Browser : IDisposable
{
    public CookieContainer Cookies { get; } = new();
    public HttpClient Http { get; }

    public Browser(Uri address) =>
        Http = new HttpClient(new HttpClientHandler { CookieContainer = Cookies }) { BaseAddress = address };

    public async Task<JsonNode?> Send(HttpMethod method, string url, object? body = null,
        HttpStatusCode expect = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, options: JsonSerializerOptions.Web);
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expect, $"{method} {url} gave {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    public Task<JsonNode?> Get(string url, HttpStatusCode expect = HttpStatusCode.OK) => Send(HttpMethod.Get, url, null, expect);
    public Task<JsonNode?> Post(string url, object? body = null, HttpStatusCode expect = HttpStatusCode.OK) =>
        Send(HttpMethod.Post, url, body, expect);

    public async Task<HubConnection> Listen()
    {
        var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(Http.BaseAddress!, "/hubs/app"), o => o.Cookies = Cookies).Build();
        await hub.StartAsync();
        return hub;
    }

    public void Dispose() => Http.Dispose();
}

/// <summary>The real app on a loopback port, with temporary folders and a fake race server.</summary>
public class TestApp : IAsyncDisposable
{
    public const string SetupPassword = "setup-password-1";
    public const string AdminPassword = "admin-password-1";

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "vroomserv-test-" + Guid.NewGuid().ToString("N"));
    public string DataPath => Path.Combine(Root, "data");
    public FakeAcServer AcServer { get; } = new();
    public WebApplication App { get; private set; } = null!;
    public Uri Address { get; private set; } = null!;
    public Browser Admin { get; private set; } = null!;

    private Dictionary<string, string?> _config = [];
    private bool _realAcServer;
    private RaceServerHash? _raceServer;

    public static async Task<TestApp> Start(string? importPath = null, Dictionary<string, string?>? config = null,
        bool realAcServer = false, RaceServerHash? raceServer = null, Func<string, Task>? before = null)
    {
        var test = new TestApp { _realAcServer = realAcServer, _raceServer = raceServer };
        test._config = new()
        {
            ["urls"] = "http://127.0.0.1:0",
            ["Vroomserv:DataPath"] = test.DataPath,
            ["Vroomserv:ImportPath"] = importPath ?? "",
            ["Vroomserv:SetupPassword"] = SetupPassword,
            ["Vroomserv:AdminName"] = "admin",
            ["Logging:LogLevel:Default"] = "Warning",
        };
        foreach (var (key, value) in config ?? []) test._config[key] = value;
        Directory.CreateDirectory(test.DataPath);
        if (before is not null) await before(test.DataPath);
        await test.Boot();

        await test.Admin.Post("/api/auth/login", new { username = "admin", password = SetupPassword });
        await test.Admin.Post("/api/auth/change-password",
            new { currentPassword = SetupPassword, newPassword = AdminPassword });
        return test;
    }

    private async Task Boot()
    {
        App = Server.App.Build(["--environment=Testing"], builder =>
        {
            builder.Configuration.AddInMemoryCollection(_config);
            if (!_realAcServer) builder.Services.AddSingleton<IAcServer>(AcServer);
            if (_raceServer is not null) builder.Services.AddSingleton(_raceServer);
        });
        App.Services.GetRequiredService<RaceManager>().PollEvery = TimeSpan.FromMilliseconds(100);
        await Server.App.InitializeAsync(App);
        await App.StartAsync();
        Address = new Uri(App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        Admin = new Browser(Address);
    }

    public T Service<T>() where T : notnull => App.Services.GetRequiredService<T>();

    /// <summary>Stops the app and starts it again on the same data.</summary>
    public async Task Restart()
    {
        Admin.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        await Boot();
        await Admin.Post("/api/auth/login", new { username = "admin", password = AdminPassword });
    }

    public async Task<Browser> AddDriver(string name)
    {
        var added = await Admin.Post("/api/users", new { username = name });
        var temporary = (string)added!["temporaryPassword"]!;
        var browser = new Browser(Address);
        await browser.Post("/api/auth/login", new { username = name, password = temporary });
        await browser.Post("/api/auth/change-password", new { currentPassword = temporary, newPassword = "driver-password" });
        return browser;
    }

    public async Task<JsonNode> Event(int id) => (await Admin.Get($"/api/events/{id}"))!;

    public async Task<JsonNode> WaitForEvent(int id, Func<JsonNode, bool> until)
    {
        for (var i = 0; ; i++)
        {
            var found = await Event(id);
            if (until(found)) return found;
            Assert.True(i < 200, "The event never got there: " + found.ToJsonString());
            await Task.Delay(50);
        }
    }

    public Task<JsonNode> WaitForState(int id, string state) => WaitForEvent(id, e => (string)e["state"]! == state);

    public async Task<List<JsonNode>> Events() => (await Admin.Get("/api/events"))!.AsArray().Select(e => e!).ToList();

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.True(i < 200, "Waited too long.");
            await Task.Delay(50);
        }
    }

    /// <summary>A new event's input with these cars on a track.</summary>
    public static EventInput Input(string name = "Club night", string track = "harbor_loop", string layout = "",
        params (string Car, int Count)[] cars)
    {
        if (cars.Length == 0) cars = [("car_a", 3), ("car_b", 2)];
        return EventIni.Usual() with
        {
            Name = name, TrackId = track, LayoutId = layout,
            Cars = cars.Select(c => new CarPick(c.Car, c.Count, [])).ToList(),
        };
    }

    public async Task<int> Create(EventInput input, bool prepare = false, Browser? by = null) =>
        (int)(await (by ?? Admin).Post("/api/events" + (prepare ? "?prepare=true" : ""), input))!["id"]!;

    public string EventFile(int id, params string[] parts) =>
        Path.Combine([DataPath, "events", id.ToString(), .. parts]);

    public async ValueTask DisposeAsync()
    {
        Admin.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
