using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Branding;

public record Picture(byte[] Bytes, string Extension, string Version = "");

public record Look(string? Name, Dictionary<string, string> Colours, Dictionary<string, Picture> Pictures);

/// <summary>A group's look in the data folder. The files are read when asked for, as they may be changed by hand.</summary>
public partial class BrandingStore(AppOptions options)
{
    public const int MaxTextBytes = 64 * 1024;
    public static readonly string[] Parts = ["logo", "background", "icon"];
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".svg"];
    private static readonly string[] ColourNames =
    [
        "background", "topBar", "panel", "raised", "line", "accent", "highlight", "heading", "mainButtonText",
        "text", "quietText", "online", "error", "stopButton", "stopButtonText",
    ];
    private static readonly JsonSerializerOptions Written = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private readonly Lock _lock = new();

    private string Folder => Path.Combine(options.DataPath, "branding");
    private string NewFolder => Folder + ".new";
    private string OldFolder => Folder + ".old";
    private string LegacyLogo => Path.Combine(options.DataPath, "logo.png");

    /// <summary>The look as it is now. A part that breaks a rule is left out.</summary>
    public Look Read()
    {
        lock (_lock)
        {
            Recover();
            var look = new Look(null, [], []);
            if (!Directory.Exists(Folder))
            {
                // Older servers: only a PNG, straight in the data folder.
                if (ReadPicture("logo", LegacyLogo) is { Extension: ".png" } legacy) look.Pictures["logo"] = legacy;
                return look;
            }
            foreach (var part in Parts)
                foreach (var file in FilesOf(part))
                    if (ReadPicture(part, file) is { } picture)
                    {
                        look.Pictures[part] = picture;
                        break;
                    }
            var text = Directory.GetFiles(Folder).FirstOrDefault(f =>
                Path.GetFileName(f).Equals("branding.json", StringComparison.OrdinalIgnoreCase));
            if (text is null || ReadFile(text, MaxTextBytes) is not { } json) return look;
            try { return ReadText(json, strict: false) with { Pictures = look.Pictures }; }
            catch (JsonException) { return look; }
        }
    }

    /// <summary>
    /// The name and colours of a branding.json. When strict, a part that breaks a rule is refused, else left out.
    /// Throws JsonException when the text is not a JSON object.
    /// </summary>
    public static Look ReadText(byte[] json, bool strict)
    {
        var start = json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        using var document = JsonDocument.Parse(json.AsMemory(start),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();

        string? name = null;
        if (root.TryGetProperty("name", out var given) && given.ValueKind != JsonValueKind.Null)
        {
            name = Text(given)?.Trim();
            if (name is not { Length: >= 1 and <= 40 })
            {
                if (strict) throw new ApiException(400, "The group name needs 1 to 40 characters.", "name");
                name = null;
            }
        }

        var colours = new Dictionary<string, string>();
        if (root.TryGetProperty("colours", out var list) && list.ValueKind != JsonValueKind.Null)
        {
            if (list.ValueKind == JsonValueKind.Object)
                foreach (var colour in list.EnumerateObject())
                {
                    if (ColourNames.Contains(colour.Name) && Text(colour.Value) is { } value && Hex().IsMatch(value))
                        colours[colour.Name] = value;
                    else if (strict)
                        throw new ApiException(400,
                            "Colours need a known name and a value such as #2f9460.", "colours");
                }
            else if (strict)
                throw new ApiException(400, "The colours are not a list of names and values.", "colours");
        }
        return new Look(name, colours, []);
    }

    /// <summary>
    /// Writes the whole look, all or nothing. Unless everything is replaced, a part that is neither given
    /// nor reset keeps its file.
    /// </summary>
    public void Save(Look look, IReadOnlyCollection<string> reset, bool replaceAll)
    {
        lock (_lock)
        {
            Recover();
            if (Directory.Exists(NewFolder)) Directory.Delete(NewFolder, true);
            Directory.CreateDirectory(NewFolder);
            foreach (var part in Parts)
            {
                if (look.Pictures.TryGetValue(part, out var picture))
                    File.WriteAllBytes(Path.Combine(NewFolder, part + picture.Extension), picture.Bytes);
                else if (replaceAll || reset.Contains(part))
                    continue;
                else if (Directory.Exists(Folder))
                    foreach (var file in FilesOf(part))
                        File.Copy(file, Path.Combine(NewFolder, Path.GetFileName(file)));
                else if (part == "logo" && ReadPicture(part, LegacyLogo) is { Extension: ".png" })
                    File.Copy(LegacyLogo, Path.Combine(NewFolder, "logo.png"));
            }
            File.WriteAllBytes(Path.Combine(NewFolder, "branding.json"), WriteText(look));

            RemoveOld();
            if (Directory.Exists(Folder)) Directory.Move(Folder, OldFolder);
            Directory.Move(NewFolder, Folder);
            try { RemoveOld(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // removed by the next save
        }
    }

    public static byte[] WriteText(Look look)
    {
        var text = new Dictionary<string, object>();
        if (look.Name is not null) text["name"] = look.Name;
        text["colours"] = look.Colours;
        return JsonSerializer.SerializeToUtf8Bytes(text, Written);
    }

    /// <summary>A save that stopped between its two renames leaves only the earlier folder: put it back.</summary>
    private void Recover()
    {
        if (!Directory.Exists(Folder) && Directory.Exists(OldFolder)) Directory.Move(OldFolder, Folder);
    }

    /// <summary>A folder someone else put here, such as root with docker cp, may only be renamed, not emptied.</summary>
    private void RemoveOld()
    {
        if (!Directory.Exists(OldFolder)) return;
        try { Directory.Delete(OldFolder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Directory.Move(OldFolder, $"{OldFolder}-{Guid.NewGuid():N}");
        }
    }

    private IEnumerable<string> FilesOf(string part) => Directory.GetFiles(Folder)
        .Where(f => Path.GetFileNameWithoutExtension(f).Equals(part, StringComparison.OrdinalIgnoreCase) &&
            Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
        .Order(StringComparer.Ordinal);

    private static Picture? ReadPicture(string part, string path)
    {
        if (ReadFile(path, PictureCheck.MaxBytes(part)) is not { } bytes) return null;
        try
        {
            var extension = PictureCheck.Check(part, bytes);
            var file = new FileInfo(path);
            return new Picture(bytes, extension, $"{file.LastWriteTimeUtc.Ticks:x}-{bytes.Length:x}");
        }
        catch (ApiException)
        {
            return null;
        }
    }

    private static byte[]? ReadFile(string path, int limit)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= limit ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return null; } // broken characters
    }

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex Hex();
}
