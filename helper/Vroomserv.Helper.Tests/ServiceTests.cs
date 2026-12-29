using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Vroomserv.Helper.Core;
using Vroomserv.Shared;
using Xunit.Abstractions;

namespace Vroomserv.Helper.Tests;

public sealed class ServiceTests : IAsyncLifetime
{
    private readonly TestFolder _folder = new();
    private readonly ITestOutputHelper _output;
    private FakeServer _server = null!;
    private HelperService _service = null!;

    public ServiceTests(ITestOutputHelper output)
    {
        _output = output;
        _folder.Car("mod_car", "Mod Car");
        _folder.Track("ring", "gp");
    }

    public async Task InitializeAsync()
    {
        _server = await FakeServer.StartAsync();
        _service = NewService();
        _service.Settings.AcFolder = _folder.Ac;
        _service.Start();
    }

    public async Task DisposeAsync()
    {
        await _service.DisposeAsync();
        await _server.DisposeAsync();
        _folder.Dispose();
    }

    private HelperService NewService() =>
        new(_folder.Data, _folder.ContentManager) { MaxRetryDelay = TimeSpan.FromSeconds(1) };

    private static async Task Until(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "Timed out waiting for " + what);
            await Task.Delay(20);
        }
    }

    private async Task PairAndSync()
    {
        await _service.PairAsync(_server.Url, FakeServer.Code.ToLowerInvariant());
        await Until(() => _service.State == ConnectionState.Connected, "the connection");
        await Until(() => _server.Thumbs.Count == 4, "the pictures");
    }

    [Fact]
    public async Task Pairs_connects_and_sends_the_catalogue_and_pictures()
    {
        await PairAndSync();

        Assert.Equal("Mod Car", Assert.Single(_server.Catalogue!.Cars).Name);
        Assert.Equal("gp", Assert.Single(_server.Catalogue.Tracks).Layouts[0].Id);
        var settings = File.ReadAllText(Path.Combine(_folder.Data, "settings.json"));
        Assert.DoesNotContain(FakeServer.Token, settings);
        var log = File.ReadAllText(Path.Combine(_folder.Data, "helper.log"));
        Assert.DoesNotContain(FakeServer.Token, log);
        Assert.DoesNotContain(FakeServer.Code, log);
    }

    [Theory]
    [InlineData("acServer")]
    [InlineData("acServer.exe")]
    public async Task Sends_the_race_server_program_when_asked_before_the_pictures(string name)
    {
        _folder.Write($"ac/server/{name}", "a made-up race server");
        _server.RaceServerNeeded = name;
        await PairAndSync();

        Assert.Equal("a made-up race server"u8.ToArray(), _server.RaceServer);
        Assert.Equal(0, _server.PicturesBeforeRaceServer);
        Assert.Null(_service.Message);
    }

    [Fact]
    public async Task A_missing_race_server_program_is_said_and_the_rest_goes_on()
    {
        _server.RaceServerNeeded = "acServer";
        await PairAndSync();

        Assert.Contains(@"server\acServer, is missing", _service.Message);
        Assert.Null(_server.RaceServer);
        Assert.Equal(ConnectionState.Connected, _service.State);
    }

    [Fact]
    public async Task A_refused_race_server_program_is_said_and_the_rest_goes_on()
    {
        _folder.Write("ac/server/acServer", "something else");
        _server.RaceServerNeeded = "acServer";
        _server.RaceServerRefusal = "That is not the race server program.";
        await PairAndSync();

        Assert.Equal("That is not the race server program.", _service.Message);
        Assert.Equal(ConnectionState.Connected, _service.State);
    }

    [Fact]
    public async Task Never_sends_another_file_the_server_names()
    {
        _folder.Write("ac/server/cfg.ini", "private");
        _server.RaceServerNeeded = "cfg.ini";
        await PairAndSync();

        Assert.Null(_server.RaceServer);
    }

    [Fact]
    public async Task A_game_folder_still_to_be_chosen_stays_said_until_one_is()
    {
        await _service.DisposeAsync();
        _service = NewService(); // not started, so Steam is not searched
        _service.Settings.AcFolder = null;
        await _service.PairAsync(_server.Url, FakeServer.Code);
        await Until(() => _service.State == ConnectionState.Connected, "the connection");
        Assert.Equal("Assetto Corsa was not found. Choose its folder.", _service.Message);

        Assert.False(_service.UseAcFolder(_folder.Data));
        Assert.True(_service.UseAcFolder(_folder.Ac));
        await Until(() => _server.Catalogue?.Cars.Count == 1, "the catalogue");
        // Sending the race files shows its own message for a moment.
        await Until(() => _service.Message is null, "the message to go");
    }

    [Fact]
    public async Task A_wrong_code_is_explained()
    {
        var error = await Assert.ThrowsAsync<PairingRejectedException>(() => _service.PairAsync(_server.Url, "WRONG000"));
        Assert.Equal("That code is not right.", error.Message);
        Assert.Equal(ConnectionState.NotPaired, _service.State);
    }

    [Fact]
    public async Task Works_with_a_server_on_the_same_PC_by_name()
    {
        await _service.PairAsync($"localhost:{new Uri(_server.Url).Port}", FakeServer.Code);
        await Until(() => _service.State == ConnectionState.Connected, "the connection");
    }

    private static List<string> Names(byte[] zip) =>
        [.. new ZipArchive(new MemoryStream(zip)).Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task Sends_only_the_race_files_the_server_misses()
    {
        _folder.Write("ac/content/tracks/ring/gp/data/drs_zones.ini", "drs");
        _folder.Write("ac/content/tracks/ring/gp/ai/fast_lane.ai", "not a race file");
        await _service.RescanAsync();
        await PairAndSync();
        await Until(() => _server.RaceFiles.Count == 3, "the race files");

        var catalogue = _server.Catalogue!;
        Assert.Equal(["data.acd"], Names(_server.RaceFiles[catalogue.Cars[0].Version]));
        Assert.Equal(["gp/data/drs_zones.ini", "gp/data/surfaces.ini", "models_gp.ini"],
            Names(_server.RaceFiles[catalogue.Tracks[0].Version]));
        Assert.Equal(["surfaces.ini"], Names(_server.RaceFiles[catalogue.GameVersion]));

        _folder.Car("second", "Second Car");
        await _service.RescanAsync();
        await Until(() => _server.RaceFiles.Count == 4, "the new car");
        Assert.Equal(4, _server.RaceFilePuts.Count);
        await Until(() => _service.Message is null, "the progress to go");
    }

    [Fact]
    public async Task One_refused_race_file_does_not_stop_the_others_or_the_pictures()
    {
        var scan = new Scanner(_folder.Data, _folder.ContentManager).Scan(_folder.Ac);
        _server.RefusedVersions[scan.Cars["mod_car"].Version] = true;
        await PairAndSync();

        Assert.Equal(3, _server.RaceFilePuts.Count);
        Assert.Equal(2, _server.RaceFiles.Count);
        await Until(() => _service.Message == "1 car or track could not be sent, so events cannot use it yet. See the log.",
            "the message");
        Assert.Contains("race files of mod_car", File.ReadAllText(Path.Combine(_folder.Data, "helper.log")));
    }

    private string CarData => Path.Combine(_folder.Ac, "content", "cars", "mod_car", "data.acd");

    private Task FirstScan() => Until(() => _service.Scan is not null && _service.Scanning is null, "the first scan");

    private int CataloguesSent => _server.Requests.Count(r => r == "PUT " + HelperProtocol.CataloguePath);

    [Fact]
    public async Task A_file_changed_after_the_scan_is_sent_in_its_new_version()
    {
        await FirstScan();
        var old = _service.Scan!.Cars["mod_car"].Version;
        File.WriteAllText(CarData, "updated after the scan");
        var updated = ContentVersion.Of([("data.acd", SHA256.HashData(File.ReadAllBytes(CarData)))]);

        await PairAndSync();
        await Until(() => _server.RaceFiles.ContainsKey(updated), "the new version");
        await Until(() => _service.Message is null, "the progress to go");

        Assert.Equal(updated, _server.Catalogue!.Cars[0].Version);
        Assert.DoesNotContain(old, _server.RaceFilePuts);
        Assert.Equal(2, CataloguesSent);
    }

    [Fact]
    public async Task A_server_that_always_refuses_causes_no_loop()
    {
        await FirstScan();
        var scan = _service.Scan!;
        foreach (var version in new[] { scan.Cars["mod_car"].Version, scan.Tracks["ring"].Version, scan.GameVersion })
            _server.RefusedVersions[version] = true;

        await PairAndSync();
        const string said = "3 cars or tracks could not be sent, so events cannot use them yet. See the log.";
        await Until(() => _service.Message == said, "the message");
        await Task.Delay(1000);

        Assert.Equal(1, CataloguesSent);
        Assert.Equal(3, _server.RaceFilePuts.Count);
        Assert.Equal(said, _service.Message);
    }

    [Fact]
    public async Task A_change_the_scan_cannot_see_is_given_up_after_a_few_rescans()
    {
        await FirstScan();
        // Same size and time, so the scan goes on taking the folder from its cache.
        var time = File.GetLastWriteTimeUtc(CarData);
        File.WriteAllText(CarData, "DATA OF MOD_CAR");
        File.SetLastWriteTimeUtc(CarData, time);

        await PairAndSync();
        await Until(() => CataloguesSent == 4, "the rescans");
        await Until(() => _service.Message?.StartsWith("1 car or track could not be sent") == true, "the message");
        await Task.Delay(1000);

        Assert.Equal(4, CataloguesSent);
    }

    [Fact]
    public async Task Every_call_says_which_protocol_it_speaks()
    {
        _folder.Write("ac/server/acServer", "a made-up race server");
        _server.RaceServerNeeded = "acServer";
        await PairAndSync();
        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("mods", [new(ContentKind.Car, "mod_car")]));
        await _server.UploadAsync("mods");
        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("bad", [new(ContentKind.Car, "..")]));
        await _server.UploadAsync("bad");

        foreach (var path in new[] { HelperProtocol.PairPath, HelperProtocol.HubPath, HelperProtocol.CataloguePath,
                     HelperProtocol.RaceServerPath, HelperProtocol.RaceFilesPath, HelperProtocol.ThumbsPath,
                     HelperProtocol.TransfersPath })
            Assert.Contains(_server.Requests, r => r.Split(' ')[1].StartsWith(path));
        Assert.Empty(_server.WithoutProtocol);
        Assert.Equal("2", _server.HubProtocol);
    }

    [Fact]
    public async Task A_mod_asked_for_in_another_version_is_refused()
    {
        await PairAndSync();
        var version = _server.Catalogue!.Cars[0].Version;

        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("right", [new(ContentKind.Car, "mod_car", version)]));
        Assert.True((await _server.UploadAsync("right")).Complete);

        _folder.Write("ac/content/cars/mod_car/data.acd", "updated since the scan");
        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("changed", [new(ContentKind.Car, "mod_car", version)]));
        Assert.Equal("Mod Car has changed on this PC.", (await _server.UploadAsync("changed")).Error);
    }

    [Fact]
    public async Task A_server_that_wants_a_newer_helper_is_said_and_tried_again_slowly()
    {
        _server.RefuseProtocol = true;
        var error = await Assert.ThrowsAsync<PairingRejectedException>(() => _service.PairAsync(_server.Url, FakeServer.Code));
        Assert.Equal("This Vroom Helper is too old. Download the new one.", error.Message);

        _server.RefuseProtocol = false;
        await PairAndSync();
        var port = new Uri(_server.Url).Port;
        await _server.DisposeAsync();
        _server = await FakeServer.StartAsync(port);
        _server.RefuseProtocol = true;
        await _service.DisposeAsync();
        _service = new HelperService(_folder.Data, _folder.ContentManager) { MaxRetryDelay = TimeSpan.FromSeconds(20) };
        _service.Start();
        await Until(() => _service.State == ConnectionState.Waiting, "the refusal");
        await Task.Delay(2500); // the first delays would have tried again twice by now

        Assert.Single(_server.Requests);
        Assert.Equal("This Vroom Helper is too old. Download the new one.", _service.Message);
        Assert.False(_service.Unreachable);
        Assert.NotNull(_service.Settings.GetToken());
    }

    [Fact]
    public async Task Streams_a_large_mod_without_holding_it_in_memory()
    {
        const int megabytes = 400;
        using (var big = File.Create(Path.Combine(_folder.Ac, "content", "cars", "mod_car", "big.kn5")))
        {
            var block = new byte[1024 * 1024];
            Random.Shared.NextBytes(block);
            for (var i = 0; i < megabytes; i++) big.Write(block);
        }
        await _service.RescanAsync();
        await PairAndSync();
        _server.KeepUploads = false;

        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var before = process.PrivateMemorySize64;
        var peak = before;
        var watch = Stopwatch.StartNew();
        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("big", [new(ContentKind.Car, "mod_car")]));
        var ended = _server.UploadAsync("big");
        while (!ended.IsCompleted)
        {
            process.Refresh();
            peak = Math.Max(peak, process.PrivateMemorySize64);
            await Task.Delay(10);
        }

        var upload = await ended;
        _output.WriteLine($"{upload.Bytes / 1e6:0} MB in {watch.Elapsed.TotalSeconds:0.0} s, memory grew by {(peak - before) / 1e6:0} MB");
        Assert.True(upload.Complete);
        Assert.True(upload.Bytes > megabytes * 1024L * 1024);
        Assert.True(peak - before < 150_000_000, $"memory grew by {(peak - before) / 1e6:0} MB");
    }

    [Fact]
    public async Task Sends_several_at_once_and_cancels_one()
    {
        _folder.Write("ac/content/cars/mod_car/big.kn5", new byte[40 * 1024 * 1024]);
        await _service.RescanAsync();
        await PairAndSync();
        _server.ReadDelayMs = 20;
        ModItem[] items = [new(ContentKind.Car, "mod_car")];

        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("stop", items));
        await _server.CallAsync(HelperProtocol.SendMods, new ModsRequest("keep", items));
        await Until(() => _server.Uploads.Count == 2 && _server.Uploads.Values.All(u => u.Bytes > 0), "both uploads");
        Assert.Equal(2, _service.Transfers.Count);

        await _server.CallAsync(HelperProtocol.CancelTransfer, "stop");
        var stopped = await _server.UploadAsync("stop");
        Assert.False(stopped.Complete);
        Assert.Null(stopped.Error);

        _server.ReadDelayMs = 0;
        var kept = await _server.UploadAsync("keep");
        Assert.True(kept.Complete);
        await Until(() => _service.Transfers.Count == 0, "the transfers to end");
    }

    [Fact]
    public async Task Reconnects_after_the_server_restarts_and_remembers_the_pairing()
    {
        await PairAndSync();
        var port = new Uri(_server.Url).Port;

        await _server.DisposeAsync();
        await Until(() => _service.State == ConnectionState.Waiting, "the loss to be noticed");
        _server = await FakeServer.StartAsync(port);
        await Until(() => _service.State == ConnectionState.Connected && _server.Catalogue is not null, "the reconnection");

        // A restart of the helper connects by itself.
        await _service.DisposeAsync();
        _service = NewService();
        _service.Start();
        await Until(() => _server.Connections == 2 && _service.State == ConnectionState.Connected, "the second start");
    }

    [Fact]
    public async Task Returns_to_pairing_when_the_token_is_refused()
    {
        await PairAndSync();
        var port = new Uri(_server.Url).Port;

        await _server.DisposeAsync();
        _server = await FakeServer.StartAsync(port);
        _server.RefuseToken = true;
        await Until(() => _service.State == ConnectionState.NotPaired, "the refusal");

        Assert.Contains("Pair again", _service.Message);
        Assert.Null(_service.Settings.GetToken());
    }
}
