using System.Drawing;
using System.Drawing.Imaging;
using System.Text;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]
[assembly: CollectionBehavior(DisableTestParallelization = true)] // one test measures memory

namespace Vroomserv.Helper.Tests;

/// <summary>A temporary folder with a made-up game folder in it.</summary>
public sealed class TestFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("vroom-test-").FullName;
    public string Ac => Path.Combine(Root, "ac");
    public string ContentManager => Path.Combine(Root, "cm");
    public string Data => Path.Combine(Root, "data");

    public TestFolder()
    {
        Directory.CreateDirectory(Path.Combine(Ac, "content", "cars"));
        Directory.CreateDirectory(Path.Combine(Ac, "content", "tracks"));
        Directory.CreateDirectory(ContentManager);
        Write("ac/system/data/surfaces.ini", "system surfaces");
    }

    public string Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    public string Write(string path, byte[] bytes)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        return full;
    }

    public void Picture(string path, int width, int height, bool transparent = false)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(transparent ? Color.Transparent : Color.SeaGreen);
            graphics.FillRectangle(Brushes.White, width / 4, height / 4, width / 2, height / 2);
        }
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        bitmap.Save(full, path.EndsWith(".png") ? ImageFormat.Png : ImageFormat.Jpeg);
    }

    public void Car(string id, string name, bool data = true)
    {
        var car = $"ac/content/cars/{id}";
        Write($"{car}/ui/ui_car.json", $$"""{"name": "{{name}}", "brand": "Test"}""");
        if (data) Write($"{car}/data.acd", $"data of {id}");
        Picture($"{car}/skins/01_red/preview.jpg", 1022, 575);
    }

    /// <summary>A track with one named layout.</summary>
    public void Track(string id, string layout)
    {
        var track = $"ac/content/tracks/{id}";
        Write($"{track}/models_{layout}.ini", $"models of {id}");
        Write($"{track}/{layout}/data/surfaces.ini", $"surfaces of {id}");
        Write($"{track}/ui/{layout}/ui_track.json", $$"""{"name": "Test Ring - {{layout}}", "pitboxes": "12", "length": "5000"}""");
        Picture($"{track}/ui/{layout}/preview.png", 1280, 720);
        Picture($"{track}/ui/{layout}/outline.png", 1000, 800, transparent: true);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
