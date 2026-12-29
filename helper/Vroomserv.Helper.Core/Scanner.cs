using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

public record ScanProgress(int Done, int Total);

public sealed class ScanResult
{
    public required string AcFolder { get; init; }
    public required IReadOnlyDictionary<string, CarInfo> Cars { get; init; }
    public required IReadOnlyDictionary<string, TrackInfo> Tracks { get; init; }
    public required IReadOnlyDictionary<string, ThumbSource> Thumbs { get; init; }
    /// <summary>Version of the game's own surfaces.ini, empty when it is not there.</summary>
    public string GameVersion { get; init; } = "";
    /// <summary>Folders that had to be read again because they changed.</summary>
    public int Rescanned { get; init; }

    public CatalogueUpload ToCatalogue() => new(
        [.. Cars.Values.OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase)],
        [.. Tracks.Values.OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase)], GameVersion);
}

[SupportedOSPlatform("windows")]
public sealed class Scanner(string dataFolder, string contentManagerFolder, Log? log = null)
{
    // Raise when the way folders are read changes, so old caches are thrown away.
    private const int CacheVersion = 2;
    private const int Parallelism = 4; // the game may be on a hard disk

    /// <param name="ListedAsOriginal">The folder's own dlc_ui file says it is original.</param>
    private record CachedCar(string Signature, CarInfo? Car, bool ListedAsOriginal, List<ThumbSource> Thumbs);
    private record CachedTrack(string Signature, TrackInfo? Track, bool ListedAsOriginal, List<ThumbSource> Thumbs);
    private record Cache(int Version, string AcFolder, Dictionary<string, CachedCar> Cars, Dictionary<string, CachedTrack> Tracks);

    private string CacheFile => Path.Combine(dataFolder, "scan.json");

    public ScanResult Scan(string acFolder, IProgress<ScanProgress>? progress = null, CancellationToken cancel = default)
    {
        var originals = OriginalContent.Load(acFolder, contentManagerFolder, log);
        var cache = LoadCache(acFolder);
        var carFolders = Folders(Path.Combine(acFolder, "content", "cars"));
        var trackFolders = Folders(Path.Combine(acFolder, "content", "tracks"));
        var next = new Cache(CacheVersion, acFolder, [], []);
        var total = carFolders.Count + trackFolders.Count;
        int done = 0, rescanned = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancel };

        Parallel.ForEach(carFolders, options, folder =>
        {
            var entry = Entry(folder, cache?.Cars, c => c.Signature,
                (files, signature) => ReadCar(folder.Name, files, signature),
                () => new CachedCar("", UnreadableCar(folder.Name), false, []), ref rescanned);
            lock (next) next.Cars[folder.Name] = entry;
            progress?.Report(new ScanProgress(Interlocked.Increment(ref done), total));
        });
        Parallel.ForEach(trackFolders, options, folder =>
        {
            var entry = Entry(folder, cache?.Tracks, t => t.Signature,
                (files, signature) => ReadTrack(folder.Name, files, signature),
                () => new CachedTrack("", null, false, []), ref rescanned);
            lock (next) next.Tracks[folder.Name] = entry;
            progress?.Report(new ScanProgress(Interlocked.Increment(ref done), total));
        });

        SaveCache(next);

        var cars = next.Cars.Values.Where(c => c.Car is not null).ToDictionary(c => c.Car!.Id,
            c => c.Car! with { Original = c.ListedAsOriginal || originals.HasCar(c.Car!.Id) }, StringComparer.OrdinalIgnoreCase);
        var tracks = next.Tracks.Values.Where(t => t.Track is not null).ToDictionary(t => t.Track!.Id,
            t => t.Track! with { Original = t.ListedAsOriginal || originals.HasTrack(t.Track!.Id) }, StringComparer.OrdinalIgnoreCase);
        var thumbs = next.Cars.Values.SelectMany(c => c.Thumbs).Concat(next.Tracks.Values.SelectMany(t => t.Thumbs))
            .DistinctBy(t => t.Hash).ToDictionary(t => t.Hash);

        return new ScanResult
        {
            AcFolder = acFolder, Cars = cars, Tracks = tracks, Thumbs = thumbs, Rescanned = rescanned,
            GameVersion = GameVersion(acFolder),
        };
    }

    private static List<DirectoryInfo> Folders(string parent) => new DirectoryInfo(parent)
        .EnumerateDirectories()
        .Where(d => !ContentFiles.IsLink(d) && ContentId.IsSafe(d.Name))
        .ToList();

    /// <summary>Takes a folder from the cache when nothing in it changed. One bad folder never stops the scan.</summary>
    private T Entry<T>(DirectoryInfo folder, Dictionary<string, T>? cached, Func<T, string> signatureOf,
        Func<List<ContentFile>, string, T> read, Func<T> failed, ref int rescanned) where T : class
    {
        try
        {
            var files = ContentFiles.List(folder.FullName);
            var signature = Signature(files);
            if (cached is not null && cached.TryGetValue(folder.Name, out var old) && signatureOf(old) == signature) return old;
            Interlocked.Increment(ref rescanned);
            return read(files, signature);
        }
        catch (Exception e)
        {
            log?.Write($"Could not read {folder.Name}: {e.Message}");
            return failed();
        }
    }

    private string GameVersion(string acFolder)
    {
        try { return RaceFiles.GameFile(acFolder) is { } file ? RaceFiles.GameVersion(file) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Write($"Could not read the game's surfaces.ini: {e.Message}");
            return "";
        }
    }

    /// <summary>Null when a race file cannot be read, so the folder is read again next time.</summary>
    private string? VersionOf(string id, List<ContentFile> raceFiles)
    {
        try { return RaceFiles.Version(raceFiles); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Write($"Could not read the race files of {id}: {e.Message}");
            return null;
        }
    }

    private static CarInfo UnreadableCar(string id) =>
        new(id, id, null, false, "Vroom Helper could not read this car's folder.", 0, null, []);

    private static string Signature(List<ContentFile> files)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        foreach (var file in files)
            sha.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"{file.Relative}|{file.Size}|{file.ModifiedUtc.Ticks}\n")));
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private static Dictionary<string, ContentFile> ByPath(List<ContentFile> files) =>
        files.ToDictionary(f => f.Relative, StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, string> Fields(Dictionary<string, ContentFile> files, string path, params string[] names)
    {
        if (!files.TryGetValue(path, out var file)) return [];
        try { return LenientJson.ReadFields(file.FullPath, names); }
        catch (IOException e) { log?.Write($"Could not read {file.FullPath}: {e.Message}"); return []; }
    }

    /// <summary>
    /// Mods are often made by copying a game folder, leaving its dlc_ui file behind.
    /// So the file only counts when it names the same item as the normal ui file.
    /// </summary>
    private bool DlcFileMatches(Dictionary<string, ContentFile> files, string dlcFile, string? name) =>
        files.ContainsKey(dlcFile) && name is not null &&
        string.Equals(Fields(files, dlcFile, "name").GetValueOrDefault("name"), name, StringComparison.OrdinalIgnoreCase);

    private CachedCar ReadCar(string id, List<ContentFile> list, string signature)
    {
        if (list.Count == 0) return new CachedCar(signature, null, false, []); // an empty folder is not a car

        var files = ByPath(list);
        var ui = Fields(files, "ui/ui_car.json", "name", "brand");
        var thumbs = new List<ThumbSource>();
        var skins = new List<SkinInfo>();
        string? carThumb = null;

        var skinIds = list.Select(f => f.Relative.Split('/'))
            .Where(p => p.Length > 2 && p[0].Equals("skins", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1]).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        foreach (var skin in skinIds)
        {
            var name = Fields(files, $"skins/{skin}/ui_skin.json", "skinname").GetValueOrDefault("skinname") ?? skin;
            string? hash = null;
            if (files.TryGetValue($"skins/{skin}/preview.jpg", out var preview))
            {
                var path = $"content/cars/{id}/{preview.Relative}";
                if (carThumb is null)
                {
                    var car = Thumbnails.Source(path, preview, Thumbnails.CarWidth);
                    thumbs.Add(car);
                    carThumb = car.Hash;
                }
                var thumb = Thumbnails.Source(path, preview, Thumbnails.SkinWidth);
                thumbs.Add(thumb);
                hash = thumb.Hash;
            }
            skins.Add(new SkinInfo(skin, name, hash));
        }

        string? problem = null;
        if (!files.ContainsKey("data.acd"))
            problem = list.Any(f => f.Relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
                ? "This car's data is not packed into data.acd, so it cannot be used in an event."
                : "This car has no data.acd file, so it cannot be used in an event.";

        var version = VersionOf(id, RaceFiles.OfCar(list));
        var info = new CarInfo(id, ui.GetValueOrDefault("name") ?? id, ui.GetValueOrDefault("brand"), false, problem,
            list.Sum(f => f.Size), carThumb, skins, version ?? "");
        return new CachedCar(version is null ? "" : signature, info,
            DlcFileMatches(files, "ui/dlc_ui_car.json", ui.GetValueOrDefault("name")), thumbs);
    }

    private CachedTrack ReadTrack(string id, List<ContentFile> list, string signature)
    {
        if (list.Count == 0) return new CachedTrack(signature, null, false, []);

        var files = ByPath(list);
        var thumbs = new List<ThumbSource>();
        var layouts = new List<LayoutInfo>();
        var original = false;

        // Layout "" is the track without named layouts.
        var candidates = list.Select(f => f.Relative.Split('/'))
            .Where(p => p.Length == 3 && p[0].Equals("ui", StringComparison.OrdinalIgnoreCase)
                && p[2].Equals("ui_track.json", StringComparison.OrdinalIgnoreCase))
            .Select(p => p[1]).Where(ContentId.IsSafe)
            .Where(layout => files.ContainsKey($"models_{layout}.ini"))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
        var namedModels = list.Any(f => !f.Relative.Contains('/') &&
            f.Relative.StartsWith("models_", StringComparison.OrdinalIgnoreCase) &&
            f.Relative.EndsWith(".ini", StringComparison.OrdinalIgnoreCase));
        // A track without layouts may have only its kn5 model and no models.ini.
        if (files.ContainsKey("ui/ui_track.json") &&
            (files.ContainsKey("models.ini") || (!namedModels && files.ContainsKey(id + ".kn5"))))
            candidates.Insert(0, "");

        foreach (var layout in candidates)
        {
            var folder = layout == "" ? "ui" : $"ui/{layout}";
            var ui = Fields(files, $"{folder}/ui_track.json", "name", "pitboxes", "length");
            original |= DlcFileMatches(files, $"{folder}/dlc_ui_track.json", ui.GetValueOrDefault("name"));

            int? pitboxes = int.TryParse(ui.GetValueOrDefault("pitboxes"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null;

            layouts.Add(new LayoutInfo(layout, ui.GetValueOrDefault("name") ?? (layout == "" ? id : layout),
                pitboxes, ui.GetValueOrDefault("length"),
                Thumb($"{folder}/preview.png", Thumbnails.PreviewWidth, false),
                Thumb($"{folder}/outline.png", Thumbnails.OutlineSize, true)));
        }

        var version = VersionOf(id, RaceFiles.OfTrack(list, layouts));
        var info = new TrackInfo(id, TrackName(id, layouts), false, list.Sum(f => f.Size), layouts, version ?? "");
        return new CachedTrack(version is null ? "" : signature, info, original, thumbs);

        string? Thumb(string path, int width, bool outline)
        {
            if (!files.TryGetValue(path, out var file)) return null;
            var source = Thumbnails.Source($"content/tracks/{id}/{file.Relative}", file, width, outline);
            thumbs.Add(source);
            return source.Hash;
        }
    }

    /// <summary>The plain layout's name, else the words all layout names start with.</summary>
    private static string TrackName(string id, List<LayoutInfo> layouts)
    {
        if (layouts.Count == 0) return id;
        if (layouts[0].Id == "" || layouts.Count == 1) return layouts[0].Name;

        var words = layouts.Select(l => l.Name.Split(' ')).ToList();
        var common = 0;
        while (words.All(w => w.Length > common && w[common].Equals(words[0][common], StringComparison.OrdinalIgnoreCase)))
            common++;
        var name = string.Join(' ', words[0].Take(common)).TrimEnd(' ', '-', ':', ',', '(', '|');
        return name.Length >= 3 ? name : id;
    }

    private Cache? LoadCache(string acFolder)
    {
        try
        {
            if (!File.Exists(CacheFile)) return null;
            using var stream = File.OpenRead(CacheFile);
            var cache = JsonSerializer.Deserialize<Cache>(stream);
            return cache is { Version: CacheVersion } && cache.AcFolder == acFolder ? cache : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveCache(Cache cache)
    {
        try
        {
            Directory.CreateDirectory(dataFolder);
            using (var stream = File.Create(CacheFile + ".tmp")) JsonSerializer.Serialize(stream, cache);
            File.Move(CacheFile + ".tmp", CacheFile, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Write($"Could not save the scan cache: {e.Message}");
        }
    }
}
