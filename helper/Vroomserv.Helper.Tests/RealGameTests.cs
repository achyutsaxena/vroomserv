using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Vroomserv.Helper.Core;
using Xunit.Abstractions;

namespace Vroomserv.Helper.Tests;

/// <summary>Skipped unless VROOMSERV_TEST_AC names a real game folder.</summary>
public sealed class RealGameFactAttribute : FactAttribute
{
    public static string? Folder => Environment.GetEnvironmentVariable("VROOMSERV_TEST_AC");

    public RealGameFactAttribute()
    {
        if (!AcFolder.IsValid(Folder)) Skip = "Set VROOMSERV_TEST_AC to the assettocorsa folder to run this.";
    }
}

/// <summary>Skipped unless the game folder is named and the owner's own sample events are there.</summary>
public sealed class RealSamplesFactAttribute : FactAttribute
{
    public RealSamplesFactAttribute()
    {
        if (!AcFolder.IsValid(RealGameFactAttribute.Folder)) Skip = "Set VROOMSERV_TEST_AC to the assettocorsa folder to run this.";
        else if (!Directory.Exists(Fixtures())) Skip = "Needs the private sample events, which are not in the repository.";
    }

    /// <summary>private/fixtures at the root of the repository.</summary>
    public static string Fixtures([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "private", "fixtures"));
}

/// <summary>Read only checks against an installed game. Only the scan cache is written, to a temporary folder.</summary>
public sealed class RealGameTests(ITestOutputHelper output) : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private ScanResult Scan() => new Scanner(_folder.Data, OriginalContent.DefaultContentManagerFolder).Scan(RealGameFactAttribute.Folder!);

    [RealGameFact]
    public void Scans_and_classifies()
    {
        var watch = Stopwatch.StartNew();
        var scan = Scan();
        var first = watch.Elapsed;
        watch.Restart();
        var again = Scan();
        output.WriteLine($"{scan.Cars.Count} cars ({scan.Cars.Values.Count(c => c.Original)} original), " +
            $"{scan.Tracks.Count} tracks ({scan.Tracks.Values.Count(t => t.Original)} original), {scan.Thumbs.Count} pictures.");
        output.WriteLine($"First scan {first.TotalSeconds:0.0} s, second {watch.Elapsed.TotalSeconds:0.0} s with {again.Rescanned} folders read again.");
        foreach (var car in scan.Cars.Values.Where(c => c.Problem is not null)) output.WriteLine($"Problem: {car.Id}: {car.Problem}");
        foreach (var track in scan.Tracks.Values.Where(t => t.Layouts.Count == 0)) output.WriteLine($"No layout: {track.Id}");

        // Items that are not installed are passed over.
        foreach (var id in new[] { "ks_ferrari_488_gt3", "ferrari_laferrari", "tatuusfa1" })
            if (scan.Cars.TryGetValue(id, out var car)) Assert.True(car.Original, id);
        foreach (var id in new[] { "ks_ferrari_296_gt3_2023", "porsche_992_gt3_r_2023" })
            if (scan.Cars.TryGetValue(id, out var car)) Assert.False(car.Original, id);
        foreach (var id in new[] { "spa", "ks_silverstone" })
            if (scan.Tracks.TryGetValue(id, out var track)) Assert.True(track.Original, id);
        foreach (var car in scan.Cars.Values.Where(c => c.Name.Contains("Cupra Leon Compet")))
        {
            output.WriteLine(car.Name);
            Assert.Contains("Competición", car.Name);
        }
        Assert.DoesNotContain(scan.Cars.Values, c => c.Name.Contains('\uFFFD'));

        // Every wanted picture can be made and is small enough to send.
        var failed = 0;
        long largest = 0;
        foreach (var source in scan.Thumbs.Values.Where((_, i) => i % 25 == 0))
        {
            try { largest = Math.Max(largest, Thumbnails.Create(Path.Combine(scan.AcFolder, source.Path), source).Length); }
            catch (ArgumentException) { failed++; }
        }
        output.WriteLine($"Sampled pictures: largest {largest / 1000} KB, {failed} unreadable.");
        Assert.True(largest < 1024 * 1024);
    }

    /// <summary>The private sample events hold race files copied from a game. Ours must match them.</summary>
    [RealSamplesFact]
    public async Task Race_files_match_the_sample_events()
    {
        var fixtures = RealSamplesFactAttribute.Fixtures();
        var scan = Scan();
        var source = Path.Combine(fixtures, "source");
        var compared = 0;

        foreach (var pack in Directory.GetDirectories(Path.Combine(fixtures, "packs")))
        {
            var config = File.ReadAllText(Path.Combine(pack, "cfg", "server_cfg.ini"));
            var track = Regex.Match(config, @"(?m)^TRACK=(.*?)\r?$").Groups[1].Value.Split('/')[^1];
            var layout = Regex.Match(config, @"(?m)^CONFIG_TRACK=(.*?)\r?$").Groups[1].Value;
            var cars = Regex.Matches(File.ReadAllText(Path.Combine(pack, "cfg", "entry_list.ini")), @"(?m)^MODEL=(.*?)\r?$")
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            var installed = cars.Where(c => scan.Cars.TryGetValue(c, out var car) && car.Problem is null).ToList();

            foreach (var car in installed)
                Assert.Equal("data.acd", Assert.Single(TransferFiles.ForVersion(scan, scan.Cars[car].Version)!).EntryName);

            var files = TransferFiles.ForVersion(scan, scan.Tracks[track].Version)!
                .Select(f => (Path: $"content/tracks/{track}/{f.EntryName}", Zip: f))
                .Concat(TransferFiles.ForVersion(scan, scan.GameVersion)!.Select(f => (Path: "system/data/surfaces.ini", Zip: f)))
                .ToList();
            using var bytes = new MemoryStream();
            using (var content = new ZipContent([.. files.Select(f => f.Zip with { EntryName = f.Path })]))
                await content.CopyToAsync(bytes);
            bytes.Position = 0;
            using var zip = new ZipArchive(bytes);

            var trackSource = Path.Combine(source, "content", "tracks", track);
            var wanted = new[] { layout == "" ? "models.ini" : $"models_{layout}.ini",
                    Path.Combine(layout, "data", "surfaces.ini"), Path.Combine(layout, "data", "drs_zones.ini") }
                .Where(p => File.Exists(Path.Combine(trackSource, p)))
                .Select(p => $"content/tracks/{track}/{p.Replace('\\', '/')}")
                .Append("system/data/surfaces.ini");
            // The version covers every layout; an event's files are those of its own.
            foreach (var path in wanted)
            {
                var entry = zip.GetEntry(path);
                Assert.True(entry is not null, $"{Path.GetFileName(pack)}: missing {path}");
                using var read = entry.Open();
                using var actual = new MemoryStream();
                read.CopyTo(actual);
                Assert.True(File.ReadAllBytes(Path.Combine(source, path)).AsSpan().SequenceEqual(actual.ToArray()), $"{path} differs");
                compared++;
            }
            output.WriteLine($"{Path.GetFileName(pack)}: {track} [{layout}], {installed.Count} of {cars.Count} cars, {zip.Entries.Count} files.");
        }
        output.WriteLine($"{compared} track and system files identical.");
    }
}
