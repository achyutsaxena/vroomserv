using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Vroomserv.Server.Events;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

public static class Samples
{
    private const string MadeUp = "made-up", Private = "private";

    /// <summary>
    /// The sample sets and how many events each holds: the made-up one, and the owner's own events in
    /// private/fixtures when that folder exists. It is not part of the repository.
    /// </summary>
    public static IEnumerable<object[]> Sets()
    {
        yield return [MadeUp, 4];
        if (Directory.Exists(Folder(Private))) yield return [Private, 12];
    }

    /// <summary>Read from the source tree, so files removed from it do not linger in the build output.</summary>
    public static string Folder(string set = MadeUp) => set == MadeUp
        ? Path.Combine(Root(), "server", "Vroomserv.Server.Tests", "Fixtures")
        : Path.Combine(Root(), "private", "fixtures");

    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    public static string Packs => PacksOf();
    public static string PacksOf(string set = MadeUp) => Path.Combine(Folder(set), "packs");

    public static IEnumerable<IniFile> ServerConfigs(string set = MadeUp) => Directory.GetDirectories(PacksOf(set))
        .Select(d => IniFile.Parse(File.ReadAllText(Path.Combine(d, "cfg", "server_cfg.ini"))));

    /// <summary>The race files behind every version handed out, so a fake helper can send them.</summary>
    public static ConcurrentDictionary<string, Dictionary<string, byte[]>> Files { get; } = new();

    public static string Version(params (string Path, byte[] Bytes)[] files)
    {
        var version = ContentVersion.Of(files.Select(f => (f.Path, SHA256.HashData(f.Bytes))));
        Files[version] = files.ToDictionary(f => f.Path, f => f.Bytes);
        return version;
    }

    public static CarInfo Car(string id, bool original = false, string? problem = null, params string[] skins) =>
        new(id, id.Replace('_', ' '), null, original, problem, 1000, null,
            skins.Select(s => new SkinInfo(s, s, null)).ToList(),
            problem is null ? Version(("data.acd", System.Text.Encoding.UTF8.GetBytes(id))) : "");

    /// <summary>A car whose data is <paramref name="data"/>, so another version than the usual one.</summary>
    public static CarInfo Changed(string id, string data, params string[] skins) =>
        Car(id, skins: skins) with { Version = Version(("data.acd", System.Text.Encoding.UTF8.GetBytes(data))) };

    /// <summary>A track with its race files from the samples, or made up ones when the samples lack it.</summary>
    public static TrackInfo Track(string id, IEnumerable<string> layouts, string set = MadeUp, bool original = false,
        string? name = null)
    {
        var list = layouts.ToList();
        var folder = Path.Combine(Folder(set), "source", "content", "tracks", id);
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.ini", SearchOption.AllDirectories)
                .Select(f => (Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes(f))).ToArray()
            : list.Select(l => ((l == "" ? "" : l + "/") + "data/surfaces.ini",
                System.Text.Encoding.UTF8.GetBytes(id))).ToArray();
        return new TrackInfo(id, name ?? id, original, 5000,
            list.Select(l => new LayoutInfo(l, l, 40, "4.088 m", null, null)).ToList(), Version(files));
    }

    public static string GameVersion(string set = MadeUp) => Version(("surfaces.ini",
        File.ReadAllBytes(Path.Combine(Folder(set), "source", "system", "data", "surfaces.ini"))));

    /// <summary>A library of just these.</summary>
    public static CatalogueUpload Library(CarInfo[] cars, params TrackInfo[] tracks) =>
        new(cars, tracks, GameVersion());

    /// <summary>Everything the sample events use, plus a few made-up cars and tracks.</summary>
    public static CatalogueUpload Catalogue(string set = MadeUp)
    {
        var cars = ServerConfigs(set).SelectMany(c => c["SERVER"].Get("CARS")!.Split(';')).Distinct()
            .Select(id => Car(id)).ToList();
        cars.Add(Car("car_a", skins: ["red", "blue", "green"]));
        cars.Add(Car("car_b"));
        cars.Add(Car("car_original", original: true));
        cars.Add(Car("car_broken", problem: "It has no data file."));

        var tracks = ServerConfigs(set)
            .Select(c => (Id: c["SERVER"].Get("TRACK")!.Split('/')[^1], Layout: c["SERVER"].Get("CONFIG_TRACK")!))
            .Distinct().GroupBy(t => t.Id)
            .Select(g => Track(g.Key, g.Select(t => t.Layout), set))
            .ToList();
        tracks.Add(Track("track_original", [""], original: true, name: "Original track"));
        tracks.Add(new TrackInfo("track_without_layouts", "Unraceable", false, 1, []));
        return new CatalogueUpload(cars, tracks, GameVersion(set));
    }
}
