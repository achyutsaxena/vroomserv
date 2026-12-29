using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using Vroomserv.Helper.Core;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Tests;

public sealed class ScanTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private ScanResult Scan() => new Scanner(_folder.Data, _folder.ContentManager).Scan(_folder.Ac);

    private Dictionary<string, string> Read(byte[] bytes) =>
        LenientJson.ReadFields(_folder.Write("x.json", bytes), "name", "pitboxes");

    [Fact]
    public void Reads_raw_line_breaks_tabs_and_trailing_commas()
    {
        var fields = Read(Encoding.UTF8.GetBytes("{\r\n \"description\": \"one\r\ntwo\tthree\", \"name\": \"A \\\"B\\\"\", \"pitboxes\": 24,\r\n}"));
        Assert.Equal("A \"B\"", fields["name"]);
        Assert.Equal("24", fields["pitboxes"]);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("iso-8859-1")]
    [InlineData("utf-16")]
    public void Reads_names_in_any_encoding(string encoding)
    {
        var coding = Encoding.GetEncoding(encoding);
        byte[] bytes = [.. encoding == "utf-16" ? coding.GetPreamble() : [], .. coding.GetBytes("{\"name\": \"Competición 2024\"}")];
        Assert.Equal("Competición 2024", Read(bytes)["name"]);
    }

    [Fact]
    public void Keeps_a_utf8_name_when_another_byte_is_not_utf8()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("{\"name\": \"Nür\", \"geo\": \"50"), 0xB0, .. "\"}"u8];
        Assert.Equal("Nür", Read(bytes)["name"]);
    }

    [Fact]
    public void Picks_values_out_of_hopeless_json()
    {
        var fields = Read("{ \"name\": \"Broken Car\" \"oops\" }}}"u8.ToArray());
        Assert.Equal("Broken Car", fields["name"]);
    }

    [Fact]
    public void Lists_only_layouts_that_can_be_raced()
    {
        _folder.Track("ring", "full course");
        _folder.Track("ring", "short");
        _folder.Write("ac/content/tracks/ring/ui/unfinished/ui_track.json", """{"name": "No models file"}""");
        _folder.Write("ac/content/tracks/ring/models_hidden.ini", "no ui folder");
        _folder.Write("ac/content/tracks/oval/ui/ui_track.json", """{"name": "Oval", "pitboxes": "8"}""");
        _folder.Write("ac/content/tracks/oval/models.ini", "m");
        _folder.Write("ac/content/tracks/bare/ui/ui_track.json", """{"name": "Bare"}""");
        _folder.Write("ac/content/tracks/bare/bare.kn5", "model");

        var tracks = Scan().Tracks;

        Assert.Equal(["full course", "short"], tracks["ring"].Layouts.Select(l => l.Id));
        Assert.Equal("Test Ring", tracks["ring"].Name);
        Assert.Equal(12, tracks["ring"].Layouts[0].Pitboxes);
        Assert.Equal("5000", tracks["ring"].Layouts[0].Length);
        Assert.Equal("", Assert.Single(tracks["oval"].Layouts).Id);
        Assert.Equal("Oval", tracks["oval"].Name);
        Assert.Single(tracks["bare"].Layouts);
    }

    [Fact]
    public void Describes_cars_and_skips_empty_folders()
    {
        _folder.Car("good", "Good Car");
        _folder.Write("ac/content/cars/good/skins/02_blue/ui_skin.json", """{"skinname": "Blue Flash"}""");
        _folder.Car("nodata", "No Data", data: false);
        _folder.Car("unpacked", "Unpacked", data: false);
        _folder.Write("ac/content/cars/unpacked/data/car.ini", "x");
        _folder.Write("ac/content/cars/badui/ui/ui_car.json", "not json at all");
        _folder.Write("ac/content/cars/badui/data.acd", "x");
        Directory.CreateDirectory(Path.Combine(_folder.Ac, "content", "cars", "empty"));

        var cars = Scan().Cars;

        Assert.Equal(["badui", "good", "nodata", "unpacked"], cars.Keys.Order());
        var good = cars["GOOD"];
        Assert.Equal(("Good Car", "Test", null as string), (good.Name, good.Brand, good.Problem));
        Assert.Equal(["01_red", "Blue Flash"], good.Skins.Select(s => s.Name));
        Assert.Equal(new DirectoryInfo(Path.Combine(_folder.Ac, "content", "cars", "good"))
            .GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length), good.SizeBytes);
        Assert.Contains("no data.acd", cars["nodata"].Problem);
        Assert.Contains("not packed", cars["unpacked"].Problem);
        Assert.Equal("badui", cars["badui"].Name);
    }

    [Fact]
    public void Makes_small_pictures_when_asked()
    {
        _folder.Car("good", "Good Car");
        _folder.Track("ring", "gp");
        var scan = Scan();

        (int Width, int Height, int Alpha) Picture(string? hash)
        {
            var source = scan.Thumbs[hash!];
            Assert.Matches("^[0-9a-f]{40}$", source.Hash);
            var bytes = Thumbnails.Create(Path.Combine(scan.AcFolder, source.Path), source);
            using var image = new Bitmap(new MemoryStream(bytes));
            return (image.Width, image.Height, image.GetPixel(0, 0).A);
        }

        Assert.Equal(480, Picture(scan.Cars["good"].ThumbHash).Width);
        Assert.Equal(240, Picture(scan.Cars["good"].Skins[0].ThumbHash).Width);
        var layout = scan.Tracks["ring"].Layouts[0];
        Assert.Equal(960, Picture(layout.PreviewHash).Width);
        Assert.Equal((400, 320, 0), Picture(layout.OutlineHash));
    }

    [Fact]
    public void Reads_again_only_what_changed()
    {
        _folder.Car("one", "One");
        _folder.Car("two", "Two");
        var first = Scan();
        Assert.Equal(2, first.Rescanned);
        Assert.Equal(0, Scan().Rescanned);

        _folder.Write("ac/content/cars/two/ui/ui_car.json", """{"name": "Two, renamed"}""");
        _folder.Picture("ac/content/cars/two/skins/01_red/preview.jpg", 500, 300);
        var third = Scan();

        Assert.Equal(1, third.Rescanned);
        Assert.Equal("Two, renamed", third.Cars["two"].Name);
        Assert.NotEqual(first.Cars["two"].ThumbHash, third.Cars["two"].ThumbHash);
        Assert.Equal(first.Cars["one"].ThumbHash, third.Cars["one"].ThumbHash);
    }

    [Fact]
    public void Gives_each_car_and_track_the_version_of_its_race_files()
    {
        _folder.Car("one", "One");
        _folder.Car("nodata", "No Data", data: false);
        _folder.Track("ring", "gp");
        var first = Scan();
        static string Of(params (string Path, string Text)[] files) => ContentVersion.Of(
            files.Select(f => (f.Path, SHA256.HashData(Encoding.UTF8.GetBytes(f.Text)))));

        Assert.Equal(Of(("data.acd", "data of one")), first.Cars["one"].Version);
        Assert.Equal(Of(), first.Cars["nodata"].Version);
        Assert.Equal(Of(("models_gp.ini", "models of ring"), ("gp/data/surfaces.ini", "surfaces of ring")), first.Tracks["ring"].Version);
        Assert.Equal(Of(("surfaces.ini", "system surfaces")), first.GameVersion);
        Assert.Equal(first.GameVersion, first.ToCatalogue().GameVersion);

        _folder.Picture("ac/content/cars/one/skins/01_red/preview.jpg", 500, 300);
        _folder.Write("ac/content/tracks/ring/gp/ai/fast_lane.ai", "ai");
        var skinned = Scan();
        Assert.Equal(2, skinned.Rescanned);
        Assert.Equal(first.Cars["one"].Version, skinned.Cars["one"].Version);
        Assert.Equal(first.Tracks["ring"].Version, skinned.Tracks["ring"].Version);

        _folder.Write("ac/content/cars/one/data.acd", "new physics");
        _folder.Write("ac/content/tracks/ring/gp/data/surfaces.ini", "new surfaces");
        _folder.Write("ac/system/data/surfaces.ini", "new system surfaces");
        var changed = Scan();
        Assert.NotEqual(first.Cars["one"].Version, changed.Cars["one"].Version);
        Assert.NotEqual(first.Tracks["ring"].Version, changed.Tracks["ring"].Version);
        Assert.NotEqual(first.GameVersion, changed.GameVersion);

        // Kept in the cache, and each layout counts.
        Assert.Equal(changed.Cars["one"].Version, Scan().Cars["one"].Version);
        _folder.Track("ring", "short");
        Assert.NotEqual(changed.Tracks["ring"].Version, Scan().Tracks["ring"].Version);
        File.Delete(Path.Combine(_folder.Ac, "system", "data", "surfaces.ini"));
        Assert.Equal("", Scan().GameVersion);
    }

    [Fact]
    public void A_race_file_that_cannot_be_read_is_tried_again_next_time()
    {
        _folder.Car("one", "One");
        _folder.Car("two", "Two");
        using (new FileStream(Path.Combine(_folder.Ac, "content", "cars", "one", "data.acd"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var scan = Scan();
            Assert.Equal("", scan.Cars["one"].Version);
            Assert.Equal("One", scan.Cars["one"].Name);
            Assert.NotEqual("", scan.Cars["two"].Version);
        }
        var again = Scan();
        Assert.Equal(1, again.Rescanned);
        Assert.NotEqual("", again.Cars["one"].Version);
    }

    [Fact]
    public void Knows_original_content()
    {
        _folder.Write("cm/KunosContent.json", """{"tracks": ["base_track"], "layouts": {}}""");
        _folder.Write("cm/KunosDlcs.json", """[{"cars": ["dlc_car"], "tracks": ["dlc_track"]}]""");
        _folder.Write("ac/content/sfx/GUIDs.txt", "{1} event:/cars/Sound_Car/engine_ext\r\n");
        _folder.Car("DLC_Car", "In a DLC");
        _folder.Car("sound_car", "Has game sounds");
        _folder.Car("ks_mod", "A mod with the game's prefix");
        _folder.Car("flagged", "Flagged Car");
        _folder.Write("ac/content/cars/flagged/ui/dlc_ui_car.json", "{\"name\": \"Flagged Car\",\n\"description\": \"a\nb\"}");
        _folder.Car("copied", "Made from a copy");
        _folder.Write("ac/content/cars/copied/ui/dlc_ui_car.json", """{"name": "Some Game Car"}""");
        _folder.Track("Base_Track", "gp");
        _folder.Track("dlc_track", "gp");
        _folder.Track("mod_track", "gp");
        _folder.Track("flagged_track", "gp");
        _folder.Write("ac/content/tracks/flagged_track/ui/gp/dlc_ui_track.json", """{"name": "Test Ring - gp"}""");

        var scan = Scan();

        Assert.Equal(["DLC_Car", "flagged", "sound_car"], scan.Cars.Values.Where(c => c.Original).Select(c => c.Id).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(["Base_Track", "dlc_track", "flagged_track"], scan.Tracks.Values.Where(t => t.Original).Select(t => t.Id).Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Uses_the_built_in_lists_without_content_manager()
    {
        var originals = OriginalContent.Load(_folder.Ac, Path.Combine(_folder.Root, "nowhere"));

        Assert.All(["ks_ferrari_488_gt3", "ferrari_laferrari", "tatuusfa1"], id => Assert.True(originals.HasCar(id), id));
        Assert.All(["spa", "ks_silverstone"], id => Assert.True(originals.HasTrack(id), id));
        Assert.False(originals.HasCar("ks_ferrari_296_gt3_2023"));
    }
}
