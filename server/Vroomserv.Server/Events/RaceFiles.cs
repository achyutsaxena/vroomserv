using System.IO.Compression;
using System.Text;

namespace Vroomserv.Server.Events;

/// <summary>Unpacks the zip of race files Vroom Helper sends.</summary>
public static class RaceFiles
{
    public const long MaxBytes = 200 * 1024 * 1024;

    /// <summary>The paths the zip may hold, and whether each must be there.</summary>
    public static Dictionary<string, bool> Expected(string trackId, string layoutId, IEnumerable<string> carIds)
    {
        var track = $"content/tracks/{trackId}/";
        var expected = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            [track + (layoutId == "" ? "models.ini" : $"models_{layoutId}.ini")] = false,
            [Data(trackId, layoutId) + "surfaces.ini"] = true,
            [Data(trackId, layoutId) + "drs_zones.ini"] = false,
            ["system/data/surfaces.ini"] = true,
        };
        foreach (var car in carIds) expected[$"content/cars/{car}/data.acd"] = true;
        return expected;
    }

    private static string Data(string trackId, string layoutId) =>
        $"content/tracks/{trackId}/{(layoutId == "" ? "" : layoutId + "/")}data/";

    /// <summary>Writes content/ and system/ under <paramref name="folder"/>.</summary>
    public static void Unpack(Stream zip, string folder, EventInput input)
    {
        var expected = Expected(input.TrackId, input.LayoutId, input.Cars.Select(c => c.CarId));
        var names = expected.Keys.ToDictionary(k => k, k => k, StringComparer.OrdinalIgnoreCase);
        var surfaces = Data(input.TrackId, input.LayoutId) + "surfaces.ini";

        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var left = MaxBytes;
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            // Only our own path strings are used to write, never the text from the zip.
            if (!names.TryGetValue(name, out var path) || !seen.Add(path))
                throw new InvalidDataException($"Vroom Helper sent a file that was not asked for: {name}");

            using var source = entry.Open();
            var bytes = ReadLimited(source, ref left);
            if (input.Csp.Required && path == surfaces)
            {
                path = "content/tracks/csp/" + surfaces["content/tracks/".Length..];
                bytes = CspSurfaces(bytes);
            }
            var target = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, bytes);
        }

        var missing = expected.Where(p => p.Value && !seen.Contains(p.Key)).Select(p => p.Key).ToList();
        if (missing.Count > 0)
            throw new InvalidDataException("Vroom Helper did not send " + string.Join(", ", missing));
    }

    private static byte[] ReadLimited(Stream source, ref long left)
    {
        var result = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = source.Read(buffer)) > 0)
        {
            if ((left -= read) < 0) throw new InvalidDataException("The race files are larger than 200 MB.");
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    /// <summary>Renames the first [SURFACE_0] to [CSPFACE_0]. Every other byte stays.</summary>
    private static byte[] CspSurfaces(byte[] bytes)
    {
        var at = bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes("[SURFACE_0]"));
        if (at >= 0) Encoding.ASCII.GetBytes("[CSPFACE_0]").CopyTo(bytes, at);
        return bytes;
    }
}
