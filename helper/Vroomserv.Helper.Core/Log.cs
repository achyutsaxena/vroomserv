namespace Vroomserv.Helper.Core;

/// <summary>A small log file that keeps one older copy. Never pass tokens or pairing codes to it.</summary>
public sealed class Log(string folder)
{
    private const long MaxBytes = 1024 * 1024;
    private readonly string _path = Path.Combine(folder, "helper.log");
    private readonly Lock _lock = new();

    public void Write(string message)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes) File.Move(_path, _path + ".old", true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch (IOException) { } // logging must never stop the app
            catch (UnauthorizedAccessException) { }
        }
    }
}
