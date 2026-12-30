using System.IO.Compression;
using System.Text.Json;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Branding;

/// <summary>The look as one zip of the same files as in the data folder.</summary>
public static class Brandfiles
{
    public const int MaxBytes = 10 * 1024 * 1024;
    private const int MaxEntries = 200;

    public static byte[] Write(Look look)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "branding.json", BrandingStore.WriteText(look));
            foreach (var (part, picture) in look.Pictures) Add(zip, part + picture.Extension, picture.Bytes);
        }
        return buffer.ToArray();
    }

    /// <summary>Checks everything in the zip. Nothing is written to disk here.</summary>
    public static Look Read(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxEntries) throw Refuse("The brandfiles hold too many files.");

            // Files are matched by name alone, whatever folder they are in.
            var found = new Dictionary<string, ZipArchiveEntry>();
            foreach (var entry in zip.Entries)
            {
                var file = entry.FullName.Split('/', '\\')[^1].ToLowerInvariant();
                var part = Path.GetFileNameWithoutExtension(file);
                var wanted = file == "branding.json" ? file
                    : BrandingStore.Parts.Contains(part) && BrandingStore.Extensions.Contains(Path.GetExtension(file)) ? part
                    : null;
                if (wanted is not null && !found.TryAdd(wanted, entry))
                    throw Refuse($"The brandfiles hold two files for {wanted}.");
            }
            if (found.Count == 0) throw Refuse("There is nothing in this zip that changes the look.");

            var look = new Look(null, [], []);
            if (found.Remove("branding.json", out var text))
            {
                var json = Unpack(text, BrandingStore.MaxTextBytes);
                if (json.Length > BrandingStore.MaxTextBytes) throw Refuse("branding.json is too large.");
                look = BrandingStore.ReadText(json, strict: true);
            }
            foreach (var (part, entry) in found)
            {
                var picture = Unpack(entry, PictureCheck.MaxBytes(part));
                look.Pictures[part] = new Picture(picture, PictureCheck.Check(part, picture));
            }
            return look;
        }
        catch (JsonException)
        {
            throw Refuse("branding.json in the brandfiles cannot be read.");
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException)
        {
            throw Refuse("This is not a brandfiles zip, or it is damaged.");
        }
    }

    /// <summary>Reads at most one byte past the limit, whatever size the zip claims.</summary>
    private static byte[] Unpack(ZipArchiveEntry entry, int limit)
    {
        using var stream = entry.Open();
        var buffer = new byte[limit + 1];
        var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return buffer[..length];
    }

    private static void Add(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name).Open();
        stream.Write(bytes);
    }

    private static ApiException Refuse(string message) => new(400, message, "brandfiles");
}
