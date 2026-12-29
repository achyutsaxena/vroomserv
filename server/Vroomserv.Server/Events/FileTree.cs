namespace Vroomserv.Server.Events;

public static class FileTree
{
    /// <summary>
    /// Makes an event's results folder, or opens up one that is there. On Linux acServer makes it without
    /// any permissions, so results are lost and the event's folder cannot be replaced or deleted.
    /// </summary>
    public static void OpenResults(string eventFolder)
    {
        var results = Directory.CreateDirectory(Path.Combine(eventFolder, "results"));
        if (!OperatingSystem.IsWindows())
            results.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    }

    /// <summary>Copies a folder. Unreadable things and links are skipped.</summary>
    public static void Copy(string from, string to, ILogger? log = null)
    {
        var source = new DirectoryInfo(from);
        if (!source.Exists || source.LinkTarget is not null) return;
        FileSystemInfo[] entries;
        try { entries = source.GetFileSystemInfos(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.LogWarning("Skipped unreadable folder {Folder}", from);
            return;
        }

        Directory.CreateDirectory(to);
        foreach (var entry in entries)
        {
            var target = Path.Combine(to, entry.Name);
            if (entry.LinkTarget is not null) continue;
            if (entry is DirectoryInfo)
            {
                Copy(entry.FullName, target, log);
                continue;
            }
            try
            {
                // Read and write rather than File.Copy, so read-only permissions are not carried over.
                using var input = File.OpenRead(entry.FullName);
                using var output = File.Create(target);
                input.CopyTo(output);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log?.LogWarning("Skipped unreadable file {File}", entry.FullName);
            }
        }
    }
}
