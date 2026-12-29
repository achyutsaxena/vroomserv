using System.Security.Cryptography;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

/// <summary>The files that decide the version of a car or track. See docs/api.md.</summary>
public static class RaceFiles
{
    /// <param name="files">Every file in the car's folder.</param>
    public static List<ContentFile> OfCar(IEnumerable<ContentFile> files) =>
        [.. files.Where(f => Same(f.Relative, "data.acd"))];

    /// <param name="files">Every file in the track's folder.</param>
    public static List<ContentFile> OfTrack(IEnumerable<ContentFile> files, IEnumerable<LayoutInfo> layouts)
    {
        var data = layouts.Select(l => l.Id == "" ? "data/" : l.Id + "/data/").Append("data/")
            .SelectMany(folder => new[] { folder + "surfaces.ini", folder + "drs_zones.ini" })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. files.Where(f => IsModels(f.Relative) || data.Contains(f.Relative))];
    }

    public static string Version(IEnumerable<ContentFile> raceFiles) =>
        ContentVersion.Of([.. raceFiles.Select(f => (f.Relative, Hash(f.FullPath)))]);

    /// <summary>The game's own surfaces.ini, or null when it is not there.</summary>
    public static FileInfo? GameFile(string acFolder)
    {
        var file = new FileInfo(Path.Combine(acFolder, "system", "data", "surfaces.ini"));
        return file.Exists && !ContentFiles.IsLink(file) ? file : null;
    }

    public static string GameVersion(FileInfo file) => ContentVersion.Of([("surfaces.ini", Hash(file.FullName))]);

    private static bool IsModels(string path) => !path.Contains('/') && (Same(path, "models.ini") ||
        (path.StartsWith("models_", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) &&
         ContentId.IsSafe(path["models_".Length..^".ini".Length]))); // the server refuses any other name

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    private static byte[] Hash(string path)
    {
        using var stream = ContentFiles.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
