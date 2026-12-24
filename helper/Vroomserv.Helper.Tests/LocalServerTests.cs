using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Vroomserv.Helper.Core;

namespace Vroomserv.Helper.Tests;

public sealed class LocalServerTests : IDisposable
{
    private readonly TestFolder _folder = new();
    private readonly int _port = FreePort();
    private readonly LocalServer _server;

    private static string FakeProgram => Path.Combine(AppContext.BaseDirectory, "Vroomserv.Helper.Tests.FakeServer.exe");

    public LocalServerTests() => _server = NewServer(FakeProgram);

    private LocalServer NewServer(string program) => new(_folder.Data, program,
        new Dictionary<string, string?> { ["ASPNETCORE_URLS"] = $"http://localhost:{_port}" });

    public void Dispose()
    {
        _server.Dispose();
        _folder.Dispose();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>The fake server and its child.</summary>
    private Process[] Running() => [.. File.ReadAllText(Path.Combine(_server.DataPath, "pids.txt")).Split(' ')
        .Select(id => Process.GetProcessById(int.Parse(id)))];

    private string[] Seen() => File.ReadAllLines(Path.Combine(_server.DataPath, "settings-seen.txt"));

    private static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "Waited too long.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Starts_and_stops_with_everything_it_started()
    {
        await _server.StartAsync("boss", "first-password");
        Assert.Equal(ServerState.Running, _server.State);
        Assert.Contains("AdminName=boss", Seen());
        Assert.Contains("SetupPassword=first-password", Seen());
        var running = Running();

        _server.Stop();

        Assert.Equal(ServerState.Stopped, _server.State);
        Assert.All(running, p => Assert.True(p.WaitForExit(5000)));
        var log = File.ReadAllText(Path.Combine(_folder.Data, "helper.log"));
        Assert.DoesNotContain("first-password", log);
    }

    [Fact]
    public async Task The_password_is_passed_only_at_the_first_start()
    {
        await _server.StartAsync("boss", "first-password");
        var code = Seen().Single(l => l.StartsWith("PairingCode="));
        _server.Stop();
        await _server.StartAsync("boss", "first-password");

        Assert.Contains("SetupPassword=", Seen());
        Assert.DoesNotContain(code, Seen()); // a new code every start
    }

    [Fact]
    public async Task A_server_that_dies_is_said_and_takes_its_child_with_it()
    {
        await _server.StartAsync("boss", "first-password");
        var running = Running();

        running[0].Kill(); // the server only

        await Until(() => _server.State == ServerState.Failed);
        Assert.Equal("The server stopped unexpectedly.", _server.Problem);
        Assert.True(running[1].WaitForExit(5000));
    }

    [Fact]
    public async Task A_port_in_use_and_missing_files_are_said()
    {
        using (var other = new TcpListener(IPAddress.Loopback, _port))
        {
            other.Start();
            await _server.StartAsync("boss", "first-password");
            Assert.Equal(ServerState.Failed, _server.State);
            Assert.Contains($"port {_port}", _server.Problem);
        }

        using var missing = NewServer(Path.Combine(_folder.Root, "nothing.exe"));
        await missing.StartAsync();
        Assert.Contains("server files are missing", missing.Problem);
    }

    [Fact]
    public async Task Pairs_by_itself_once_the_game_is_found()
    {
        await using var helper = new HelperService(_folder.Data, _folder.ContentManager);
        await _server.StartAsync("boss", "first-password");

        await _server.PairAsync(helper); // no game yet
        Assert.Null(helper.Settings.GetToken());

        helper.Settings.AcFolder = _folder.Ac;
        await _server.PairAsync(helper);
        Assert.Equal("test-token", helper.Settings.GetToken());
        Assert.True(_server.IsHere(helper.Settings.ServerUrl));
        Assert.DoesNotContain("test-token", File.ReadAllText(Path.Combine(_folder.Data, "settings.json")));
    }

    [Fact]
    public void Lists_this_PC_first_and_leaves_out_virtual_adapters()
    {
        var found = LocalServer.Addresses(8100,
        [
            (IPAddress.Parse("100.90.1.2"), false),
            (IPAddress.Parse("172.20.0.1"), false), // virtual, no gateway
            (IPAddress.Parse("169.254.3.4"), true),
            (IPAddress.Parse("192.168.0.10"), true),
        ]);

        Assert.Equal(["localhost:8100", "192.168.0.10:8100", "100.90.1.2:8100"], found.Select(a => a.Address));
        Assert.Equal("Tailscale", found[2].Label);
    }
}
