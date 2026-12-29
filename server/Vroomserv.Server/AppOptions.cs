namespace Vroomserv.Server;

/// <summary>The "Vroomserv" section of the configuration. The defaults suit the Docker image.</summary>
public class AppOptions
{
    public string DataPath { get; set; } = "/data";
    /// <summary>Existing server folders to copy in. May be empty or missing.</summary>
    public string? ImportPath { get; set; } = "/import";
    /// <summary>acServer on Linux, acServer.exe on Windows.</summary>
    public string? AcServerPath { get; set; } = "/app/acServer";
    public int RacePort { get; set; } = 9600;
    public int RaceHttpPort { get; set; } = 8081;
    public string? JoinHost { get; set; }
    public string AdminName { get; set; } = "admin";
    public string? SetupPassword { get; set; }
    /// <summary>A pairing code to accept from the start, for the admin, under the same rules as one made on the My Vroom Helper page.</summary>
    public string? PairingCode { get; set; }

    public string EventsPath => Path.Combine(DataPath, "events");
    public string ThumbsPath => Path.Combine(DataPath, "thumbs");
    public string TempPath => Path.Combine(DataPath, "tmp");
    public string LibrariesPath => Path.Combine(DataPath, "libraries");
    public string RaceFilesPath => Path.Combine(DataPath, "race-files");
    public string EventPath(int id) => Path.Combine(EventsPath, id.ToString());

    public static string RaceServerName => OperatingSystem.IsWindows() ? "acServer.exe" : "acServer";
    /// <summary>Where the program Vroom Helper sends is kept.</summary>
    public string UploadedRaceServerPath => Path.Combine(DataPath, "race-server", RaceServerName);
    /// <summary>The race server program to run, or null while there is none.</summary>
    public string? RaceServerFile => File.Exists(AcServerPath) ? AcServerPath
        : File.Exists(UploadedRaceServerPath) ? UploadedRaceServerPath : null;
}
