using System.Diagnostics;
using System.IO.Compression;
using Vroomserv.Helper.Core;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Tests;

public sealed class TransferTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public TransferTests()
    {
        _folder.Car("mod_car", "Mod Car");
        _folder.Car("nodata", "No Data", data: false);
        _folder.Car("tatuusfa1", "Original Car");
        _folder.Track("ring", "full course");
        _folder.Write("ac/content/tracks/ring/full course/data/drs_zones.ini", "drs");
    }

    public void Dispose() => _folder.Dispose();

    private ScanResult Scan() => new Scanner(_folder.Data, _folder.ContentManager).Scan(_folder.Ac);

    private static async Task<MemoryStream> Zip(List<ZipSource> files)
    {
        var stream = new MemoryStream();
        using var content = new ZipContent(files);
        await content.CopyToAsync(stream);
        stream.Position = 0;
        return stream;
    }

    private static List<string> Names(Stream zip) =>
        [.. new ZipArchive(zip).Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("../mod_car")]
    [InlineData("mod_car/../tatuusfa1")]
    [InlineData("mod_car\\ui")]
    [InlineData("C:")]
    [InlineData("mod_car.")]
    [InlineData("not_installed")]
    public void Refuses_ids_that_are_unsafe_or_unknown(string id)
    {
        var scan = Scan();
        Assert.Throws<TransferRefusedException>(() => TransferFiles.ForMods(scan, new("t", [new(ContentKind.Car, id)])));
        Assert.Throws<TransferRefusedException>(() => TransferFiles.ForMods(scan, new("t", [new(ContentKind.Track, id)])));
    }

    [Fact]
    public async Task Builds_the_race_files_of_a_version_at_their_paths_in_the_folder()
    {
        _folder.Write("ac/content/tracks/ring/models.ini", "plain");
        _folder.Write("ac/content/tracks/ring/data/surfaces.ini", "root");
        _folder.Write("ac/content/tracks/ring/other/data/surfaces.ini", "not a layout");
        _folder.Write("ac/content/tracks/ring/models_.ini", "no layout name");
        var scan = Scan();

        using var zip = await Zip(TransferFiles.ForVersion(scan, scan.Tracks["ring"].Version)!);

        Assert.Equal(
        [
            "data/surfaces.ini",
            "full course/data/drs_zones.ini",
            "full course/data/surfaces.ini",
            "models.ini",
            "models_full course.ini",
        ], Names(zip));
        Assert.Empty(TransferFiles.ForVersion(scan, scan.Cars["nodata"].Version)!);
        Assert.Null(TransferFiles.ForVersion(scan, "0000"));
        Assert.Null(TransferFiles.ForVersion(scan, ""));
    }

    [Fact]
    public void Refuses_a_version_the_scan_does_not_have()
    {
        var error = Assert.Throws<TransferRefusedException>(() =>
            TransferFiles.ForMods(Scan(), new("t", [new(ContentKind.Track, "ring", "0000")])));
        Assert.Equal("Test Ring - full course has changed on this PC.", error.Message);
    }

    [Fact]
    public void Refuses_original_mods()
    {
        var error = Assert.Throws<TransferRefusedException>(() =>
            TransferFiles.ForMods(Scan(), new("t", [new(ContentKind.Car, "mod_car"), new(ContentKind.Car, "tatuusfa1")])));
        Assert.Contains("original", error.Message);
    }

    [Fact]
    public async Task Zips_whole_mod_folders_without_compression_or_links()
    {
        _folder.Write("ac/content/cars/mod_car/Thumbs.db", "x");
        _folder.Write("ac/content/cars/mod_car/ui/desktop.ini", "x");
        _folder.Write("secret/private.txt", "not part of the mod");
        var link = Path.Combine(_folder.Ac, "content", "cars", "mod_car", "linked");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{link}\" \"{Path.Combine(_folder.Root, "secret")}\"")
               { CreateNoWindow = true, RedirectStandardOutput = true })!) mklink.WaitForExit();
        Assert.True(Directory.Exists(link));

        using var zip = await Zip(TransferFiles.ForMods(Scan(), new("t", [new(ContentKind.Car, "mod_car"), new(ContentKind.Track, "ring")])));
        var bytes = zip.ToArray();
        using var archive = new ZipArchive(zip);

        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("content/cars/mod_car/skins/01_red/preview.jpg", names);
        Assert.Contains("content/tracks/ring/ui/full course/outline.png", names);
        Assert.DoesNotContain(names, n => n.Contains("linked") || n.EndsWith("Thumbs.db") || n.EndsWith("desktop.ini"));
        Assert.All(archive.Entries, e => Assert.Equal(e.Length, e.CompressedLength));
        Assert.Equal(0, BitConverter.ToUInt16(bytes, 8)); // first entry's method: stored
        Directory.Delete(link); // removes the junction only
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_leaves_no_complete_zip()
    {
        var files = TransferFiles.ForMods(Scan(), new("t", [new(ContentKind.Car, "mod_car")]));
        using var locked = new FileStream(files[^1].FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        using var content = new ZipContent(files);
        using var output = new MemoryStream();

        await Assert.ThrowsAnyAsync<Exception>(() => content.CopyToAsync(output));

        Assert.NotNull(content.Failure);
        Assert.True(output.Length > 0);
        output.Position = 0;
        Assert.Throws<InvalidDataException>(() => new ZipArchive(output).Entries);
    }

    [Fact]
    public async Task Reads_files_the_game_has_open()
    {
        var files = TransferFiles.ForMods(Scan(), new("t", [new(ContentKind.Car, "mod_car")]));
        using var game = new FileStream(files[0].FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        using var zip = await Zip(files);
        Assert.Equal(files.Count, Names(zip).Count);
    }
}
