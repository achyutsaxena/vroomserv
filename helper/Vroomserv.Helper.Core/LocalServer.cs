using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Vroomserv.Helper.Core;

public enum ServerState { Stopped, Starting, Running, Failed }

/// <summary>An address the web page can be opened at.</summary>
public record ServerAddress(string Address, string Label)
{
    public string Url => "http://" + Address;
}

/// <summary>The server that runs on this PC: started, watched and stopped by Vroom Helper.</summary>
[SupportedOSPlatform("windows")]
public sealed class LocalServer : IDisposable
{
    private readonly string _program;
    private readonly Log _log;
    private readonly IReadOnlyDictionary<string, string?> _environment;
    private readonly object _lock = new();
    private ProcessJob? _job;
    private string? _code;

    public ServerState State { get; private set; }
    /// <summary>One plain sentence about why it is not running, or null.</summary>
    public string? Problem { get; private set; }
    public string DataPath { get; }
    public int Port { get; }
    public string Url => $"http://localhost:{Port}";
    /// <summary>Once there is a database, the accounts are in it and no first password is needed.</summary>
    public bool HasData => File.Exists(Path.Combine(DataPath, "vroomserv.db"));
    public TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(90);

    /// <param name="program">Vroomserv.Server.exe.</param>
    /// <param name="environment">More settings for the server, for tests.</param>
    public LocalServer(string dataFolder, string program, IReadOnlyDictionary<string, string?>? environment = null)
    {
        DataPath = Path.Combine(dataFolder, "server");
        _program = program;
        _log = new Log(dataFolder);
        _environment = environment ?? new Dictionary<string, string?>();

        // The server listens where ASPNETCORE_URLS says, which it inherits from here; 8100 otherwise.
        var urls = _environment.GetValueOrDefault("ASPNETCORE_URLS") ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        var first = urls?.Split(';')[0].Replace("*", "localhost").Replace("+", "localhost");
        Port = Uri.TryCreate(first, UriKind.Absolute, out var uri) ? uri.Port : 8100;
    }

    /// <summary>True when the address is this server, as seen from this PC.</summary>
    public bool IsHere(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Port == Port;

    /// <summary>
    /// Starts the server and returns when it answers or has failed. The name and password are for its first
    /// start only; they are passed to it and kept nowhere.
    /// </summary>
    public async Task StartAsync(string? adminName = null, string? password = null)
    {
        ProcessJob job;
        lock (_lock)
        {
            if (State is ServerState.Starting or ServerState.Running) return;
            Problem = null;
            if (!File.Exists(_program))
            {
                Fail("The server files are missing. Download Vroom Helper again and unzip everything.");
                return;
            }
            if (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == Port))
            {
                Fail($"Another program is already using port {Port}. Close it, then try again.");
                return;
            }

            var first = !HasData;
            var code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 16);
            try
            {
                Directory.CreateDirectory(DataPath);
                var environment = new Dictionary<string, string?>(_environment, StringComparer.OrdinalIgnoreCase)
                {
                    ["Vroomserv__DataPath"] = DataPath,
                    ["Vroomserv__ImportPath"] = "",
                    ["Vroomserv__AdminName"] = first ? adminName : null,
                    ["Vroomserv__SetupPassword"] = first ? password : null,
                    ["Vroomserv__PairingCode"] = code,
                };
                job = _job = new ProcessJob(_program, environment);
            }
            catch (Exception e) when (e is Win32Exception or IOException or UnauthorizedAccessException)
            {
                _log.Write($"Could not start the server: {e.Message}");
                Fail("The server could not be started.");
                return;
            }
            _code = code;
            State = ServerState.Starting;
        }
        _log.Write("Starting the server.");
        _ = job.Process.WaitForExitAsync().ContinueWith(_ => Ended(job, "The server stopped unexpectedly."),
            TaskScheduler.Default);

        // Not through a proxy: it is on this PC.
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        var limit = DateTime.UtcNow + StartLimit;
        while (IsCurrent(job))
        {
            try
            {
                using var reply = await http.GetAsync(Url + "/healthz").ConfigureAwait(false);
                if (reply.IsSuccessStatusCode)
                {
                    lock (_lock)
                        if (_job == job) State = ServerState.Running;
                    _log.Write("The server is running.");
                    return;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
            if (DateTime.UtcNow > limit) Ended(job, "The server did not answer.");
            else await Task.Delay(250).ConfigureAwait(false);
        }
    }

    private bool IsCurrent(ProcessJob job)
    {
        lock (_lock) return _job == job;
    }

    /// <summary>The server is gone or no use: end what it started, a race included.</summary>
    private void Ended(ProcessJob job, string problem)
    {
        lock (_lock)
        {
            if (_job != job) return; // stopped on purpose
            _job = null;
            job.Dispose();
            _log.Write(problem);
            Fail(problem);
        }
    }

    private void Fail(string problem)
    {
        Problem = problem;
        State = ServerState.Failed;
    }

    public void Stop()
    {
        lock (_lock)
        {
            var job = _job;
            _job = null;
            if (job is not null) _log.Write("Stopping the server.");
            job?.Dispose();
            _code = null;
            Problem = null;
            State = ServerState.Stopped;
        }
    }

    /// <summary>
    /// Pairs Vroom Helper with this server, with the code it was started with. Does nothing until the server
    /// runs and the game is found, when the helper is already paired, or once the code is used.
    /// </summary>
    public async Task PairAsync(HelperService helper)
    {
        var code = _code;
        if (code is null || State != ServerState.Running || !AcFolder.IsValid(helper.Settings.AcFolder) ||
            helper.Settings.GetToken() is not null) return;
        _code = null;
        await helper.PairAsync(Url, code);
    }

    /// <summary>This PC first, then its addresses on the networks it is connected to.</summary>
    public IReadOnlyList<ServerAddress> Addresses() => Addresses(Port,
        from adapter in NetworkInterface.GetAllNetworkInterfaces()
        where adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback
        let properties = adapter.GetIPProperties()
        let gateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork &&
                                                         !g.Address.Equals(IPAddress.Any))
        from address in properties.UnicastAddresses
        where address.Address.AddressFamily == AddressFamily.InterNetwork
        select (address.Address, gateway));

    /// <summary>Virtual adapters have no gateway, so only Tailscale's are kept from those.</summary>
    public static IReadOnlyList<ServerAddress> Addresses(int port, IEnumerable<(IPAddress Address, bool HasGateway)> found)
    {
        var network = new List<ServerAddress>();
        var tailscale = new List<ServerAddress>();
        foreach (var (address, gateway) in found)
        {
            var bytes = address.GetAddressBytes();
            if (IPAddress.IsLoopback(address) || (bytes[0] == 169 && bytes[1] == 254)) continue;
            if (bytes[0] == 100 && (bytes[1] & 0xC0) == 64) tailscale.Add(new($"{address}:{port}", "Tailscale"));
            else if (gateway) network.Add(new($"{address}:{port}", "Your network"));
        }
        return [new($"localhost:{port}", "This PC"), .. network, .. tailscale];
    }

    public void Dispose() => Stop();
}
