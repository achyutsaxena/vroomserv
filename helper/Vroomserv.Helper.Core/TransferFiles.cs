using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

public record ZipSource(string EntryName, string FilePath, long Size);

/// <summary>A request the helper will not carry out. The message is shown to the user.</summary>
public sealed class TransferRefusedException(string message) : Exception(message);

/// <summary>Picks the files for a request. Every id must be a plain folder name that the scan found.</summary>
public static class TransferFiles
{
    /// <summary>
    /// The race files to upload for a version the server wants, at their paths inside the car or track folder.
    /// Null when nothing here has that version.
    /// </summary>
    public static List<ZipSource>? ForVersion(ScanResult scan, string version)
    {
        if (version == "") return null;
        if (version == scan.GameVersion)
            return RaceFiles.GameFile(scan.AcFolder) is { } game ? [new ZipSource("surfaces.ini", game.FullName, game.Length)] : null;

        List<ContentFile> files;
        if (scan.Cars.Values.FirstOrDefault(c => c.Version == version) is { } car)
            files = RaceFiles.OfCar(ContentFiles.List(Folder(scan, "content/cars", car.Id, car.Name)));
        else if (scan.Tracks.Values.FirstOrDefault(t => t.Version == version) is { } track)
            files = RaceFiles.OfTrack(ContentFiles.List(Folder(scan, "content/tracks", track.Id, track.Name)), track.Layouts);
        else return null;
        return [.. files.Select(f => new ZipSource(f.Relative, f.FullPath, f.Size))];
    }

    public static List<ZipSource> ForMods(ScanResult scan, ModsRequest request)
    {
        var files = new List<ZipSource>();
        foreach (var item in request.Items.Distinct())
        {
            string id, name, parent, version;
            IReadOnlyList<LayoutInfo> layouts = [];
            bool original;
            if (item.Kind == ContentKind.Car)
            {
                var car = Find(scan.Cars, item.Id, "car");
                (id, name, original, parent, version) = (car.Id, car.Name, car.Original, "content/cars", car.Version);
            }
            else
            {
                var track = Find(scan.Tracks, item.Id, "track");
                (id, name, original, parent, version) = (track.Id, track.Name, track.Original, "content/tracks", track.Version);
                layouts = track.Layouts;
            }
            if (original) throw new TransferRefusedException($"{name} is original game content, so it is not sent.");

            var content = ContentFiles.List(Folder(scan, parent, id, name));
            // The scan may be old, so the files on disk are asked too.
            if (item.Version is not null && (item.Version != version || item.Version != RaceFiles.Version(
                    item.Kind == ContentKind.Car ? RaceFiles.OfCar(content) : RaceFiles.OfTrack(content, layouts))))
                throw new TransferRefusedException($"{name} has changed on this PC.");
            files.AddRange(content
                .Where(f => !IsWindowsClutter(f.Relative))
                .Select(f => new ZipSource($"{parent}/{id}/{f.Relative}", f.FullPath, f.Size)));
        }
        if (files.Count == 0) throw new TransferRefusedException("There is nothing to send.");
        return files.DistinctBy(f => f.EntryName).ToList();
    }

    private static string Folder(ScanResult scan, string parent, string id, string name)
    {
        var folder = new DirectoryInfo(Path.Combine(scan.AcFolder, parent, id));
        if (!folder.Exists || ContentFiles.IsLink(folder))
            throw new TransferRefusedException($"{name} is no longer on this PC. Rescan and try again.");
        return folder.FullName;
    }

    private static bool IsWindowsClutter(string relative)
    {
        var name = Path.GetFileName(relative);
        return name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    private static T Find<T>(IReadOnlyDictionary<string, T> items, string id, string kind) =>
        ContentId.IsSafe(id) && items.TryGetValue(id, out var item)
            ? item
            : throw new TransferRefusedException($"That {kind} is not on this PC.");
}
