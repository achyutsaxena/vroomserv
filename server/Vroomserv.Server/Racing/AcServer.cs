using Vroomserv.Server.Events;
using System.Diagnostics;

namespace Vroomserv.Server.Racing;

/// <summary>A running acServer.</summary>
public interface IAcProcess
{
    bool HasExited { get; }
    int ExitCode { get; }
    Task Exited { get; }
    void Kill();
}

/// <summary>Starts acServer and reads its HTTP pages. Replaced by a fake in tests.</summary>
public interface IAcServer
{
    /// <summary>Why no race can be started at all, or null when it can.</summary>
    string? Unavailable { get; }
    IAcProcess Start(string eventFolder, Action<string> output);
    Task<string> GetAsync(string page, CancellationToken cancel);
}

public class AcServer(AppOptions options, ILogger<AcServer> log) : IAcServer
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public string? Unavailable
    {
        get
        {
            if (options.RaceServerFile is not null) return null;
            log.LogWarning("No race server program at \"{AcServerPath}\" (Vroomserv:AcServerPath) or \"{Uploaded}\".",
                options.AcServerPath, options.UploadedRaceServerPath);
            return "The race server program is missing. Open Vroom Helper on the PC that has Assetto Corsa.";
        }
    }

    public IAcProcess Start(string eventFolder, Action<string> output)
    {
        FileTree.OpenResults(eventFolder);
        var start = new ProcessStartInfo(Path.GetFullPath(options.RaceServerFile!))
        {
            WorkingDirectory = eventFolder,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) output(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Running(process);
    }

    public Task<string> GetAsync(string page, CancellationToken cancel) =>
        _http.GetStringAsync($"http://127.0.0.1:{options.RaceHttpPort}{page}", cancel);

    private class Running(Process process) : IAcProcess
    {
        public bool HasExited => process.HasExited;
        public int ExitCode => process.HasExited ? process.ExitCode : 0;
        public Task Exited { get; } = process.WaitForExitAsync();

        public void Kill()
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
    }
}
