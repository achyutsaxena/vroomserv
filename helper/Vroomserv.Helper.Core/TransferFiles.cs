using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

public record ZipSource(string EntryName, string FilePath, long Size);

/// <summary>A request the helper will not carry out. The message is shown to the user.</summary>
public sealed class TransferRefusedException(string message) : Exception(message);

/// <summary>Picks the files for a request. Every id must be a plain folder name that the scan found.</summary>
public static class TransferFiles
{
    public static List<ZipSource> ForRace(ScanResult scan, RaceFilesRequest request)
    {
        var track = Find(scan.Tracks, request.TrackId, "track");
        var layout = track.Layouts.FirstOrDefault(l => l.Id.Equals(request.LayoutId ?? "", StringComparison.OrdinalIgnoreCase))
            ?? throw new TransferRefusedException($"The track {track.Name} does not have that layout.");

        var files = new List<ZipSource>();
        foreach (var carId in request.CarIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var car = Find(scan.Cars, carId, "car");
            Add($"content/cars/{car.Id}/data.acd", $"{car.Name} has no data.acd file.");
        }

        var trackPath = $"content/tracks/{track.Id}";
        var models = layout.Id == "" ? "models.ini" : $"models_{layout.Id}.ini";
        var data = layout.Id == "" ? $"{trackPath}/data" : $"{trackPath}/{layout.Id}/data";
        // A track without layouts can do without models.ini.
        Add($"{trackPath}/{models}", layout.Id == "" ? null : $"{track.Name} has no {models} file.");
        Add($"{data}/surfaces.ini", $"{track.Name} has no data/surfaces.ini file.");
        Add($"{data}/drs_zones.ini", null);
        Add("system/data/surfaces.ini", "The game has no system/data/surfaces.ini file.");
        return files;

        void Add(string path, string? whenMissing)
        {
            var file = new FileInfo(Path.Combine(scan.AcFolder, path));
            if (file.Exists && !ContentFiles.IsLink(file)) files.Add(new ZipSource(path, file.FullName, file.Length));
            else if (whenMissing is not null) throw new TransferRefusedException(whenMissing);
        }
    }

    public static List<ZipSource> ForMods(ScanResult scan, ModsRequest request)
    {
        var files = new List<ZipSource>();
        foreach (var item in request.Items.Distinct())
        {
            string id, name, parent;
            bool original;
            if (item.Kind == ContentKind.Car)
            {
                var car = Find(scan.Cars, item.Id, "car");
                (id, name, original, parent) = (car.Id, car.Name, car.Original, "content/cars");
            }
            else
            {
                var track = Find(scan.Tracks, item.Id, "track");
                (id, name, original, parent) = (track.Id, track.Name, track.Original, "content/tracks");
            }
            if (original) throw new TransferRefusedException($"{name} is original game content, so it is not sent.");

            var folder = new DirectoryInfo(Path.Combine(scan.AcFolder, parent, id));
            if (!folder.Exists || ContentFiles.IsLink(folder))
                throw new TransferRefusedException($"{name} is no longer on this PC. Rescan and try again.");
            files.AddRange(ContentFiles.List(folder.FullName)
                .Where(f => !IsWindowsClutter(f.Relative))
                .Select(f => new ZipSource($"{parent}/{id}/{f.Relative}", f.FullPath, f.Size)));
        }
        if (files.Count == 0) throw new TransferRefusedException("There is nothing to send.");
        return files.DistinctBy(f => f.EntryName).ToList();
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
