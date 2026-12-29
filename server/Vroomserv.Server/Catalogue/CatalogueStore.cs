using System.Text.Json;
using System.Text.RegularExpressions;
using Vroomserv.Shared;

namespace Vroomserv.Server.Catalogue;

/// <summary>One user's cars and tracks.</summary>
/// <param name="Previous">The versions each item had before (the last five), to say who changed a mod.</param>
public record Library(DateTime UpdatedAt, IReadOnlyList<CarInfo> Cars, IReadOnlyList<TrackInfo> Tracks,
    string GameVersion = "", Dictionary<string, List<string>>? Previous = null)
{
    public static string Key(ContentKind kind, string id) => $"{kind}:{id}".ToLowerInvariant();

    public IEnumerable<(string Key, string Version)> Items() =>
        Cars.Select(c => (Key(ContentKind.Car, c.Id), c.Version))
            .Concat(Tracks.Select(t => (Key(ContentKind.Track, t.Id), t.Version)));

    /// <summary>The version this library has, or null when it does not have the item.</summary>
    public string? Version(ContentKind kind, string id) => kind == ContentKind.Car
        ? Cars.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))?.Version
        : Tracks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))?.Version;
}

/// <summary>One version of a car or track, with everyone who has it.</summary>
public record Entry(ContentKind Kind, string Id, string Version, string Name, bool Original, long SizeBytes,
    IReadOnlyList<int> Owners, CarInfo? Car = null, TrackInfo? Track = null);

/// <summary>All libraries together, as they were at one moment.</summary>
public class CatalogueData
{
    private readonly Dictionary<string, List<Entry>> _byId = [];

    public IReadOnlyDictionary<int, Library> Libraries { get; }
    public int AdminId { get; }
    public DateTime? UpdatedAt { get; }
    public List<Entry> Cars { get; } = [];
    public List<Entry> Tracks { get; } = [];

    public CatalogueData(IReadOnlyDictionary<int, Library> libraries, int adminId)
    {
        Libraries = libraries;
        AdminId = adminId;
        UpdatedAt = libraries.Count == 0 ? null : libraries.Values.Max(l => l.UpdatedAt);
        var owned = libraries.OrderBy(l => l.Key).ToList();
        Merge(Cars, owned.SelectMany(l => l.Value.Cars.Select(c => (User: l.Key, Item: c))), ContentKind.Car,
            c => c.Id, c => c.Version, c => c.Original, (first, all, original) =>
            {
                var car = first with
                {
                    Original = original,
                    Skins = all.SelectMany(c => c.Skins).DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList(),
                };
                return new Entry(ContentKind.Car, car.Id, car.Version, car.Name, original, car.SizeBytes, [], Car: car);
            });
        Merge(Tracks, owned.SelectMany(l => l.Value.Tracks.Select(t => (User: l.Key, Item: t))), ContentKind.Track,
            t => t.Id, t => t.Version, t => t.Original, (first, _, original) =>
                new Entry(ContentKind.Track, first.Id, first.Version, first.Name, original, first.SizeBytes, [],
                    Track: first with { Original = original }));
    }

    /// <summary>Same id and version is one entry. Its first owner gives the name and pictures.</summary>
    private void Merge<T>(List<Entry> into, IEnumerable<(int User, T Item)> items, ContentKind kind,
        Func<T, string> id, Func<T, string> version, Func<T, bool> original, Func<T, List<T>, bool, Entry> make)
    {
        foreach (var same in items.GroupBy(i => id(i.Item), StringComparer.OrdinalIgnoreCase))
        {
            var isOriginal = same.Any(i => original(i.Item));
            var entries = same.GroupBy(i => version(i.Item))
                .Select(g => make(g.First().Item, g.Select(i => i.Item).ToList(), isOriginal)
                    with { Owners = g.Select(i => i.User).ToList() })
                .ToList();
            _byId[Library.Key(kind, same.Key)] = entries;
            into.AddRange(entries);
        }
    }

    /// <summary>Every version of an id, the default first: <paramref name="first"/>'s own, the admin's, the lowest user's.</summary>
    public IReadOnlyList<Entry> All(ContentKind kind, string id, int? first = null) =>
        _byId.TryGetValue(Library.Key(kind, id), out var entries)
            ? entries.OrderBy(e => first is { } f && e.Owners.Contains(f) ? 0 : e.Owners.Contains(AdminId) ? 1 : 2)
                .ThenBy(e => e.Owners[0]).ToList()
            : [];

    /// <summary>That version, or the default one when <paramref name="version"/> is null.</summary>
    public Entry? Find(ContentKind kind, string id, string? version = null, int? first = null) =>
        All(kind, id, first).FirstOrDefault(e => version is null || e.Version == version);

    /// <summary>Who had this version and has another one now.</summary>
    public int? ChangedBy(ContentKind kind, string id, string version) => Libraries.OrderBy(l => l.Key)
        .Where(l => l.Value.Previous?.GetValueOrDefault(Library.Key(kind, id))?.Contains(version) == true &&
            l.Value.Version(kind, id) is { } now && now != version)
        .Select(l => (int?)l.Key).FirstOrDefault();

    /// <summary>Every version whose race files some library still needs.</summary>
    public HashSet<string> UsedVersions() => Libraries.Values
        .SelectMany(l => l.Items().Select(i => i.Version).Append(l.GameVersion)).Where(v => v != "").ToHashSet();
}

/// <summary>One JSON file per library; thumbnails are files named by their hash.</summary>
public partial class CatalogueStore
{
    public const int MaxThumbBytes = 1024 * 1024;
    /// <summary>Limit on a library after unzipping. A few hundred cars with their skins need about 1 MB.</summary>
    public const int MaxCatalogueBytes = 32 * 1024 * 1024;
    private const int KeptVersions = 5;

    private readonly AppOptions _options;
    private readonly object _write = new();
    private volatile CatalogueData _data = new(new Dictionary<int, Library>(), 0);

    public CatalogueStore(AppOptions options) => _options = options;

    public CatalogueData Data => _data;

    /// <summary>Reads the libraries. The single catalogue of earlier versions becomes the admin's.</summary>
    public void Load(int adminId)
    {
        Directory.CreateDirectory(_options.LibrariesPath);
        var old = Path.Combine(_options.DataPath, "catalogue.json");
        if (File.Exists(old) && !File.Exists(FileOf(adminId))) File.Move(old, FileOf(adminId));

        var libraries = new Dictionary<int, Library>();
        foreach (var file in Directory.EnumerateFiles(_options.LibrariesPath, "*.json"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(file), out var user) &&
                JsonSerializer.Deserialize<Library>(File.ReadAllText(file), JsonSerializerOptions.Web) is { } library)
                libraries[user] = library;
        lock (_write) _data = new CatalogueData(libraries, adminId);
    }

    private string FileOf(int userId) => Path.Combine(_options.LibrariesPath, userId + ".json");

    public static string? ThumbUrl(string? hash) => hash is null ? null : "/api/thumbs/" + hash;

    public static bool IsHash(string? hash) => hash is not null && HashPattern().IsMatch(hash);

    public static bool IsVersion(string? version) => version is not null && VersionPattern().IsMatch(version);

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")]
    private static partial Regex HashPattern();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z")]
    private static partial Regex VersionPattern();

    /// <summary>Replaces one user's library and returns the thumbnails still needed.</summary>
    public List<string> Replace(int userId, CatalogueUpload upload)
    {
        // Ids and versions end up in paths and ini files, so anything that is not plain is dropped.
        var cars = (upload.Cars ?? [])
            .Where(c => c is not null && ContentId.IsSafe(c.Id))
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(c => c with
            {
                Name = c.Name ?? c.Id,
                Version = Version(c.Version),
                ThumbHash = Hash(c.ThumbHash),
                Skins = (c.Skins ?? []).Where(s => s is not null && IsSafeSkin(s.Id))
                    .Select(s => s with { Name = s.Name ?? s.Id, ThumbHash = Hash(s.ThumbHash) }).ToList(),
            }).ToList();
        var tracks = (upload.Tracks ?? [])
            .Where(t => t is not null && ContentId.IsSafe(t.Id))
            .DistinctBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
            .Select(t => t with
            {
                Name = t.Name ?? t.Id,
                Version = Version(t.Version),
                Layouts = (t.Layouts ?? []).Where(l => l is not null && (l.Id == "" || ContentId.IsSafe(l.Id)))
                    .Select(l => l with { PreviewHash = Hash(l.PreviewHash), OutlineHash = Hash(l.OutlineHash) }).ToList(),
            }).ToList();

        lock (_write)
        {
            var library = new Library(DateTime.UtcNow, cars, tracks, Version(upload.GameVersion));
            library = library with { Previous = History(_data.Libraries.GetValueOrDefault(userId), library) };
            File.WriteAllText(FileOf(userId) + ".new", JsonSerializer.Serialize(library, JsonSerializerOptions.Web));
            File.Move(FileOf(userId) + ".new", FileOf(userId), true);
            Publish(new(_data.Libraries) { [userId] = library });
            return Pictures(library).Where(h => !File.Exists(Path.Combine(_options.ThumbsPath, h))).ToList();
        }
    }

    public void Remove(int userId)
    {
        lock (_write)
        {
            File.Delete(FileOf(userId));
            if (!_data.Libraries.ContainsKey(userId)) return;
            var libraries = new Dictionary<int, Library>(_data.Libraries);
            libraries.Remove(userId);
            Publish(libraries);
        }
    }

    private void Publish(Dictionary<int, Library> libraries)
    {
        _data = new CatalogueData(libraries, _data.AdminId);
        var used = libraries.Values.SelectMany(Pictures).ToHashSet();
        foreach (var path in Directory.EnumerateFiles(_options.ThumbsPath))
            if (!used.Contains(Path.GetFileName(path)))
                File.Delete(path);
    }

    /// <summary>The helper uploads in this order, so the pictures seen most come first.</summary>
    private static List<string> Pictures(Library l) => l.Cars.Select(c => c.ThumbHash)
        .Concat(l.Tracks.SelectMany(t => t.Layouts).Select(x => x.PreviewHash))
        .Concat(l.Tracks.SelectMany(t => t.Layouts).Select(x => x.OutlineHash))
        .Concat(l.Cars.SelectMany(c => c.Skins).Select(s => s.ThumbHash))
        .OfType<string>().Distinct().ToList();

    private static Dictionary<string, List<string>> History(Library? before, Library after)
    {
        var history = before?.Previous?.ToDictionary(p => p.Key, p => p.Value.ToList()) ?? [];
        if (before is null) return history;
        var now = after.Items().ToDictionary(i => i.Key, i => i.Version);
        foreach (var (key, version) in before.Items())
        {
            if (version == "" || now.GetValueOrDefault(key) == version) continue;
            if (!history.TryGetValue(key, out var list)) history[key] = list = [];
            list.Remove(version);
            list.Add(version);
            if (list.Count > KeptVersions) list.RemoveAt(0);
        }
        return history;
    }

    // Skin folders may contain ';', which ContentId refuses, but they are never used as paths here.
    private static bool IsSafeSkin(string? id) => ContentId.IsSafe(id?.Replace(';', '_'));

    private static string? Hash(string? hash) => IsHash(hash) ? hash : null;

    private static string Version(string? version) => IsVersion(version) ? version! : "";

    /// <summary>"image/jpeg" or "image/png" from the first bytes, or null.</summary>
    public static string? ImageType(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : null;
}
