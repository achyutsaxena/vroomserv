namespace Vroomserv.Helper.Core;

/// <param name="Relative">Path inside the listed folder, with forward slashes.</param>
public record ContentFile(string Relative, string FullPath, long Size, DateTime ModifiedUtc);

/// <summary>The only way the helper touches the game folder: it lists and reads, never writes.</summary>
public static class ContentFiles
{
    public static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

    /// <summary>A junction or symlink, which could lead anywhere.</summary>
    public static bool IsLink(FileSystemInfo entry) =>
        (entry.Attributes & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget is not null;

    /// <summary>Every file under the folder, without following links. Sorted by path.</summary>
    public static List<ContentFile> List(string folder)
    {
        var files = new List<ContentFile>();
        Add(new DirectoryInfo(folder), "");
        files.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase));
        return files;

        void Add(DirectoryInfo directory, string prefix)
        {
            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            foreach (var entry in directory.EnumerateFileSystemInfos("*", options))
            {
                if (IsLink(entry)) continue;
                if (entry is DirectoryInfo sub) Add(sub, prefix + sub.Name + "/");
                else if (entry is FileInfo file)
                    files.Add(new ContentFile(prefix + file.Name, file.FullName, file.Length, file.LastWriteTimeUtc));
            }
        }
    }
}
