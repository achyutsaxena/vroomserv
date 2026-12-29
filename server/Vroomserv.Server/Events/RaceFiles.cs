using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

/// <summary>What getting an event ready takes: the files to copy, or why it cannot be done yet.</summary>
/// <param name="Wait">A first upload has not arrived yet.</param>
/// <param name="Input">The event with the versions these files are, also where it had none.</param>
public record ReadyPlan(string? Problem, bool Wait, List<(string Source, string Target)> Files, EventInput Input)
{
    public bool Possible => Problem is null && !Wait;
}

/// <summary>The race files of every library, once per version, in race-files/&lt;version&gt;/.</summary>
public class RaceFileStore(AppOptions options, CatalogueStore catalogue)
{
    public const int MaxItemBytes = 50 * 1024 * 1024;
    private const int MaxEntries = 200;

    public long MaxLibraryBytes { get; set; } = 500 * 1024 * 1024;

    /// <summary>Held while files are added, removed or copied, so that cleanup cannot take one being copied.</summary>
    public object Lock { get; } = new();

    private string Folder(string version) => Path.Combine(options.RaceFilesPath, version);

    public bool Has(string version) => CatalogueStore.IsVersion(version) && Directory.Exists(Folder(version));

    /// <summary>The versions of a library whose race files are still wanted.</summary>
    public List<string> Missing(Library library) => library.Items().Select(i => i.Version).Prepend(library.GameVersion)
        .Where(v => v != "" && !Has(v)).Distinct().ToList();

    /// <summary>Removes the versions no library uses.</summary>
    public void Cleanup()
    {
        lock (Lock)
        {
            if (!Directory.Exists(options.RaceFilesPath)) return;
            var used = catalogue.Data.UsedVersions();
            foreach (var folder in Directory.GetDirectories(options.RaceFilesPath))
                if (!used.Contains(Path.GetFileName(folder)))
                    Directory.Delete(folder, true);
        }
    }

    /// <summary>Takes the zip of one item's race files, checks it and keeps it.</summary>
    public async Task ReceiveAsync(int userId, string version, Stream body, CancellationToken cancel)
    {
        var library = catalogue.Data.Libraries.GetValueOrDefault(userId);
        ContentKind? kind = null;
        var game = library is not null && version != "" && library.GameVersion == version;
        if (library is not null && version != "")
        {
            if (library.Cars.Any(c => c.Version == version)) kind = ContentKind.Car;
            else if (library.Tracks.Any(t => t.Version == version)) kind = ContentKind.Track;
        }
        if (kind is null && !game) throw ApiException.NotFound("Your library has no such version.");

        var zip = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancel)) > 0)
        {
            if (zip.Length + read > MaxItemBytes) throw TooLarge();
            zip.Write(chunk, 0, read);
        }
        var files = Unzip(zip, kind);
        var actual = ContentVersion.Of(files.Select(f => (f.Key, SHA256.HashData(f.Value))));
        if (actual != version) throw ApiException.BadRequest("Those files are not that version.");

        var temp = Path.Combine(options.TempPath, "files-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            foreach (var (path, bytes) in files)
            {
                var target = Path.Combine(temp, path);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, bytes, cancel);
            }
            lock (Lock)
            {
                if (Has(version)) return;
                var total = library!.Items().Select(i => i.Version).Append(library.GameVersion).Distinct()
                    .Where(Has).Sum(v => new DirectoryInfo(Folder(v))
                        .EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
                if (total + files.Values.Sum(b => (long)b.Length) > MaxLibraryBytes)
                    throw new ApiException(413, "The race files of your library are too large together.");
                Directory.CreateDirectory(options.RaceFilesPath);
                Directory.Move(temp, Folder(version));
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    private static ApiException TooLarge() => new(413, "The race files of one car or track can be 50 MB at most.");

    /// <summary>The files by their lower case path. Only paths that are race files are accepted.</summary>
    /// <param name="kind">Null for the game's own surfaces.ini.</param>
    private static Dictionary<string, byte[]> Unzip(MemoryStream zip, ContentKind? kind)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries) throw ApiException.BadRequest("Too many files.");
            long left = MaxItemBytes;
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/')) continue;
                // Checked before it is ever used as a path.
                var path = name.ToLowerInvariant();
                if (!Allowed(path, kind) || files.ContainsKey(path))
                    throw ApiException.BadRequest($"That is not a race file: {name}");
                using var source = entry.Open();
                var content = new MemoryStream();
                var chunk = new byte[81920];
                int read;
                while ((read = source.Read(chunk)) > 0)
                {
                    if ((left -= read) < 0) throw TooLarge();
                    content.Write(chunk, 0, read);
                }
                files[path] = content.ToArray();
            }
        }
        catch (InvalidDataException)
        {
            throw ApiException.BadRequest("That is not a zip file.");
        }
        return files;
    }

    private static bool Allowed(string path, ContentKind? kind)
    {
        if (kind is null) return path == "surfaces.ini";
        if (kind == ContentKind.Car) return path == "data.acd";
        static bool Data(string file) => file is "surfaces.ini" or "drs_zones.ini";
        return path.Split('/') switch
        {
            [var file] => file == "models.ini" || file.StartsWith("models_") && file.EndsWith(".ini") &&
                ContentId.IsSafe(file["models_".Length..^".ini".Length]),
            ["data", var file] => Data(file),
            [var layout, "data", var file] => ContentId.IsSafe(layout) && Data(file),
            _ => false,
        };
    }

    /// <summary>Call inside <see cref="Lock"/> when the files are then copied.</summary>
    /// <param name="ownerId">The event's owner, whose own version is the default.</param>
    public ReadyPlan Plan(EventInput input, int? ownerId)
    {
        var data = catalogue.Data;
        var files = new List<(string Source, string Target)>();
        string? problem = null;
        var wait = false;
        var trackVersion = input.TrackVersion;
        var carVersions = input.Cars.ToDictionary(c => c.CarId, c => c.Version);

        Entry? Resolve(ContentKind kind, string id, string? version)
        {
            var all = data.All(kind, id, ownerId);
            var wanted = all.Where(e => version is null || e.Version == version).ToList();
            if (wanted.Count == 0)
            {
                problem ??= all.Count == 0 ? $"Nobody shares {id}."
                    : $"Nobody has this version of {all[0].Name} any more.";
                return null;
            }
            // Without a fixed version, any one whose files are here will do.
            var stored = wanted.FirstOrDefault(e => Has(e.Version));
            var entry = stored ?? wanted[0];
            if (entry.Car?.Problem is { } why)
            {
                problem ??= $"{entry.Name} cannot be used: {why}";
                return null;
            }
            if (stored is null) wait = true;
            return stored;
        }

        bool Add(string version, string path, string target)
        {
            var source = Path.Combine(Folder(version), path.ToLowerInvariant());
            if (!File.Exists(source)) return false;
            files.Add((source, target));
            return true;
        }

        if (Resolve(ContentKind.Track, input.TrackId, input.TrackVersion) is { } track)
        {
            trackVersion = track.Version;
            var folder = $"content/tracks/{input.TrackId}/";
            var layout = input.LayoutId == "" ? "" : input.LayoutId + "/";
            var models = input.LayoutId == "" ? "models.ini" : $"models_{input.LayoutId}.ini";
            Add(track.Version, models, folder + models);
            Add(track.Version, layout + "data/drs_zones.ini", folder + layout + "data/drs_zones.ini");
            if (!Add(track.Version, layout + "data/surfaces.ini", folder + layout + "data/surfaces.ini"))
                problem ??= $"{track.Name} has no {layout}data/surfaces.ini, so the race server cannot use it.";

            // The game's own surfaces come from the track's owner.
            var game = track.Owners.OrderBy(u => u == ownerId ? 0 : u == data.AdminId ? 1 : 2).ThenBy(u => u)
                .Select(u => data.Libraries[u].GameVersion).FirstOrDefault(Has);
            if (game is null || !Add(game, "surfaces.ini", "system/data/surfaces.ini")) wait = true;
        }
        foreach (var pick in input.Cars)
        {
            if (Resolve(ContentKind.Car, pick.CarId, pick.Version) is not { } car) continue;
            carVersions[pick.CarId] = car.Version;
            if (!Add(car.Version, "data.acd", $"content/cars/{pick.CarId}/data.acd"))
                problem ??= $"{car.Name} has no data.acd, so the race server cannot use it.";
        }

        return new ReadyPlan(problem, problem is null && wait, files, input with
        {
            TrackVersion = trackVersion,
            Cars = input.Cars.Select(c => c with { Version = carVersions[c.CarId] }).ToList(),
        });
    }

    /// <summary>Writes content/ and system/ under <paramref name="folder"/>.</summary>
    public static void Copy(ReadyPlan plan, string folder, EventInput input)
    {
        var surfaces = $"content/tracks/{input.TrackId}/{(input.LayoutId == "" ? "" : input.LayoutId + "/")}data/surfaces.ini";
        foreach (var (source, file) in plan.Files)
        {
            var path = file;
            var bytes = File.ReadAllBytes(source);
            if (input.Csp.Required && path == surfaces)
            {
                path = "content/tracks/csp/" + surfaces["content/tracks/".Length..];
                bytes = CspSurfaces(bytes);
            }
            var target = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }
    }

    /// <summary>Renames the first [SURFACE_0] to [CSPFACE_0]. Every other byte stays.</summary>
    private static byte[] CspSurfaces(byte[] bytes)
    {
        var at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("[SURFACE_0]"));
        if (at >= 0) Encoding.ASCII.GetBytes("[CSPFACE_0]").CopyTo(bytes, at);
        return bytes;
    }
}
