using System.Text.Json;
using System.Text.RegularExpressions;
using Vroomserv.Shared;

namespace Vroomserv.Server.Catalogue;

public record CatalogueData(DateTime? UpdatedAt, IReadOnlyList<CarInfo> Cars, IReadOnlyList<TrackInfo> Tracks)
{
    public CarInfo? Car(string id) => Cars.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    public TrackInfo? Track(string id) => Tracks.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The catalogue is one JSON file; thumbnails are files named by their hash.</summary>
public partial class CatalogueStore
{
    public const int MaxThumbBytes = 1024 * 1024;
    /// <summary>Limit on the catalogue after unzipping. A few hundred cars with their skins need about 1 MB.</summary>
    public const int MaxCatalogueBytes = 32 * 1024 * 1024;

    private readonly AppOptions _options;
    private readonly string _file;
    private readonly object _write = new();
    private volatile CatalogueData _data = new(null, [], []);

    public CatalogueStore(AppOptions options)
    {
        _options = options;
        _file = Path.Combine(options.DataPath, "catalogue.json");
        if (File.Exists(_file))
            _data = JsonSerializer.Deserialize<CatalogueData>(File.ReadAllText(_file), JsonSerializerOptions.Web) ?? _data;
    }

    public CatalogueData Data => _data;

    public static string? ThumbUrl(string? hash) => hash is null ? null : "/api/thumbs/" + hash;

    public static bool IsHash(string? hash) => hash is not null && HashPattern().IsMatch(hash);

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")]
    private static partial Regex HashPattern();

    /// <summary>Replaces the catalogue and returns the thumbnails still needed.</summary>
    public List<string> Replace(CatalogueUpload upload)
    {
        // Ids end up in paths and ini files, so anything that is not a plain folder name is dropped.
        var cars = (upload.Cars ?? [])
            .Where(c => c is not null && ContentId.IsSafe(c.Id))
            .DistinctBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .Select(c => c with
            {
                Name = c.Name ?? c.Id,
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
                Layouts = (t.Layouts ?? []).Where(l => l is not null && (l.Id == "" || ContentId.IsSafe(l.Id)))
                    .Select(l => l with { PreviewHash = Hash(l.PreviewHash), OutlineHash = Hash(l.OutlineHash) }).ToList(),
            }).ToList();

        // The helper uploads in this order, so the pictures seen most come first.
        var wanted = cars.Select(c => c.ThumbHash)
            .Concat(tracks.SelectMany(t => t.Layouts).Select(l => l.PreviewHash))
            .Concat(tracks.SelectMany(t => t.Layouts).Select(l => l.OutlineHash))
            .Concat(cars.SelectMany(c => c.Skins).Select(s => s.ThumbHash))
            .OfType<string>().Distinct().ToList();
        var used = wanted.ToHashSet();

        lock (_write)
        {
            var data = new CatalogueData(DateTime.UtcNow, cars, tracks);
            File.WriteAllText(_file + ".new", JsonSerializer.Serialize(data, JsonSerializerOptions.Web));
            File.Move(_file + ".new", _file, true);
            _data = data;
            foreach (var path in Directory.EnumerateFiles(_options.ThumbsPath))
                if (!used.Contains(Path.GetFileName(path)))
                    File.Delete(path);
            return wanted.Where(h => !File.Exists(Path.Combine(_options.ThumbsPath, h))).ToList();
        }
    }

    // Skin folders may contain ';', which ContentId refuses, but they are never used as paths here.
    private static bool IsSafeSkin(string? id) => ContentId.IsSafe(id?.Replace(';', '_'));

    private static string? Hash(string? hash) => IsHash(hash) ? hash : null;

    /// <summary>"image/jpeg" or "image/png" from the first bytes, or null.</summary>
    public static string? ImageType(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
        : null;
}
