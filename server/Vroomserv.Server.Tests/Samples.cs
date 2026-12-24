using System.Runtime.CompilerServices;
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

    public static CarInfo Car(string id, bool original = false, string? problem = null, params string[] skins) =>
        new(id, id.Replace('_', ' '), null, original, problem, 1000, null,
            skins.Select(s => new SkinInfo(s, s, null)).ToList());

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
            .Select(g => new TrackInfo(g.Key, g.Key, false, 5000,
                g.Select(t => new LayoutInfo(t.Layout, t.Layout, 40, "4.088 m", null, null)).ToList()))
            .ToList();
        tracks.Add(new TrackInfo("track_original", "Original track", true, 5000,
            [new LayoutInfo("", "Main", null, "5901", null, null)]));
        tracks.Add(new TrackInfo("track_without_layouts", "Unraceable", false, 1, []));
        return new CatalogueUpload(cars, tracks);
    }
}
