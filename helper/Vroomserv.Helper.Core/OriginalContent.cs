using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vroomserv.Helper.Core;

/// <summary>Which cars and tracks were sold with the game or its DLC.</summary>
public sealed class OriginalContent
{
    private readonly HashSet<string> _cars = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _tracks = new(StringComparer.OrdinalIgnoreCase);

    public static string DefaultContentManagerFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AcTools Content Manager", "Data", "Miscellaneous");

    public bool HasCar(string id) => _cars.Contains(id);
    public bool HasTrack(string id) => _tracks.Contains(id);

    /// <summary>Reads Content Manager's lists and the game's sound list. Built-in copies stand in for missing files.</summary>
    public static OriginalContent Load(string acFolder, string contentManagerFolder, Log? log = null)
    {
        var result = new OriginalContent();

        using var stream = typeof(OriginalContent).Assembly.GetManifestResourceStream("original-ids.json")!;
        var builtIn = JsonDocument.Parse(stream).RootElement;

        var kunos = Read(Path.Combine(contentManagerFolder, "KunosContent.json"), log);
        var dlcs = Read(Path.Combine(contentManagerFolder, "KunosDlcs.json"), log);

        if (kunos is { ValueKind: JsonValueKind.Object } base_) Add(result._tracks, base_, "tracks");
        if (dlcs is { ValueKind: JsonValueKind.Array } packs)
            foreach (var pack in packs.EnumerateArray())
            {
                Add(result._cars, pack, "cars");
                Add(result._tracks, pack, "tracks");
            }

        var guids = Path.Combine(acFolder, "content", "sfx", "GUIDs.txt");
        var haveSounds = File.Exists(guids);
        if (haveSounds)
            foreach (Match match in Regex.Matches(LenientJson.ReadText(guids), "event:/cars/([^/\r\n]+)/"))
                result._cars.Add(match.Groups[1].Value);

        if (kunos is null || dlcs is null)
        {
            log?.Write("Content Manager's content lists were not found, using the built-in copy.");
            Add(result._tracks, builtIn, "tracks");
        }
        if (dlcs is null || !haveSounds) Add(result._cars, builtIn, "cars");
        return result;
    }

    private static JsonElement? Read(string file, Log? log)
    {
        if (!File.Exists(file)) return null;
        var json = LenientJson.Parse(LenientJson.ReadText(file));
        if (json is null) log?.Write($"Could not read {Path.GetFileName(file)}.");
        return json;
    }

    private static void Add(HashSet<string> set, JsonElement owner, string name)
    {
        if (owner.TryGetProperty(name, out var ids) && ids.ValueKind == JsonValueKind.Array)
            foreach (var id in ids.EnumerateArray())
                if (id.GetString() is { } value) set.Add(value);
    }
}
