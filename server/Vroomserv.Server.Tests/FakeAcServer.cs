using System.Text.Json;
using Vroomserv.Server.Racing;

namespace Vroomserv.Server.Tests;

public class FakeProcess : IAcProcess
{
    private readonly TaskCompletionSource _exited = new();
    public bool HasExited => _exited.Task.IsCompleted;
    public int ExitCode { get; private set; }
    public Task Exited => _exited.Task;
    public void Kill() => _exited.TrySetResult();

    public void Crash(int code)
    {
        ExitCode = code;
        _exited.TrySetResult();
    }
}

public class FakeAcServer : IAcServer
{
    public string? Unavailable => null;
    public List<(string Folder, FakeProcess Process)> Started { get; } = [];
    public List<(string Name, string Model)> Drivers { get; set; } = [];

    public IAcProcess Start(string eventFolder, Action<string> output)
    {
        var process = new FakeProcess();
        Started.Add((eventFolder, process));
        output("Server started");
        return process;
    }

    // The shape of the pages of the real acServer 1.15.
    public Task<string> GetAsync(string page, CancellationToken cancel)
    {
        if (Started.Count == 0 || Started[^1].Process.HasExited) throw new HttpRequestException("not running");
        object body = page == "/INFO"
            ? new { clients = Drivers.Count, maxclients = 5, session = 0, sessiontypes = new[] { 2, 3 }, timeleft = 500 }
            : new
            {
                Cars = Drivers.Select(d => new { d.Model, DriverName = d.Name, IsConnected = true })
                    .Append(new { Model = "car_a", DriverName = "", IsConnected = false }),
            };
        return Task.FromResult(JsonSerializer.Serialize(body));
    }
}
