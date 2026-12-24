using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.SignalR.Client;
using Vroomserv.Server.Events;

namespace Vroomserv.Server.Tests;

public class RaceTests
{
    private static async Task<(TestApp App, int First, int Second)> Start(Dictionary<string, string?>? config = null)
    {
        var app = await TestApp.Start(importPath: Samples.Packs, config: config);
        var events = await app.Events();
        return (app, (int)events[0]["id"]!, (int)events[1]["id"]!);
    }

    private static Task<JsonNode> Race(TestApp app, string state) => Task.Run(async () =>
    {
        for (var i = 0; ; i++)
        {
            var race = (await app.Admin.Get("/api/race"))!;
            if ((string)race["state"]! == state) return race;
            Assert.True(i < 100, "The race never got there: " + race.ToJsonString());
            await Task.Delay(50);
        }
    });

    [Fact]
    public async Task Starting_shows_status_and_a_join_link_and_pushes_changes()
    {
        var (app, first, _) = await Start();
        await using var __ = app;
        await using var live = await app.Admin.Listen();
        var pushed = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        live.On<JsonNode>("raceChanged", status =>
        {
            if ((string)status["state"]! == "running") pushed.TrySetResult(status);
        });
        Assert.Equal("stopped", (string)(await app.Admin.Get("/api/race"))!["state"]!);
        Assert.Empty(app.AcServer.Started);   // nothing starts by itself

        await app.Admin.Post($"/api/events/{first}/start", new { confirm = false });
        var race = await Race(app, "running");
        Assert.Equal(app.EventFile(first), Assert.Single(app.AcServer.Started).Folder);
        Assert.Equal("qualify", (string)race["session"]!);
        Assert.Equal(500, (int)race["secondsLeft"]!);
        Assert.Equal("acmanager://race/online/join?ip=127.0.0.1&httpPort=8081", (string)race["joinUrl"]!);
        Assert.False((bool)race["hasPassword"]!);
        Assert.True((bool)race["event"]!["running"]!);
        Assert.Equal("running", (string)(await pushed.Task.WaitAsync(TimeSpan.FromSeconds(5)))["state"]!);

        await app.Admin.Send(HttpMethod.Delete, $"/api/events/{first}", expect: HttpStatusCode.Conflict);
        await app.Admin.Post("/api/race/stop", new { confirm = false });
        Assert.True(app.AcServer.Started[0].Process.HasExited);
        await Race(app, "stopped");
    }

    [Fact]
    public async Task Stopping_or_replacing_with_drivers_needs_confirmation_and_is_recorded()
    {
        var (app, first, second) = await Start(new() { ["Vroomserv:JoinHost"] = "race.example" });
        await using var _ = app;
        using var sam = await app.AddDriver("sam");
        await sam.Post($"/api/events/{first}/start", new { confirm = false });
        app.AcServer.Drivers = [("Alex", "car_a"), ("Jo", "car_b")];
        var race = await Race(app, "running");
        Assert.Equal("race.example:8081", (string)race["joinAddress"]!);

        foreach (var url in new[] { "/api/race/stop", $"/api/events/{second}/start" })
        {
            var refused = await sam.Post(url, new { confirm = false }, HttpStatusCode.Conflict);
            Assert.Equal("driversConnected", (string)refused!["code"]!);
            Assert.Equal(2, refused["drivers"]!.AsArray().Count);
        }
        Assert.Single(app.AcServer.Started);

        await sam.Post($"/api/events/{second}/start", new { confirm = true });
        Assert.True(app.AcServer.Started[0].Process.HasExited);
        await sam.Post("/api/race/stop", new { confirm = true });
        var texts = (await app.Admin.Get("/api/activity"))!.AsArray().Select(a => (string)a!["text"]!).ToList();
        Assert.Contains(texts, t => t.StartsWith("sam replaced ") && t.Contains("(2 drivers connected)"));
        Assert.Contains(texts, t => t.StartsWith("sam stopped ") && t.EndsWith("(2 drivers connected)."));
    }

    [Fact]
    public async Task A_race_server_that_exits_shows_as_crashed()
    {
        var (app, first, _) = await Start();
        await using var __ = app;
        await app.Admin.Post($"/api/events/{first}/start", new { confirm = false });
        app.AcServer.Started[0].Process.Crash(2);

        var race = await Race(app, "crashed");
        Assert.Contains("exit code 2", (string)race["message"]!);
        Assert.Null(race["joinUrl"]);
    }

    [Fact]
    public async Task Without_the_race_server_program_the_app_runs_and_says_why_it_cannot_start()
    {
        var missing = Path.Combine(Path.GetTempPath(), "nowhere", "acServer");
        await using var app = await TestApp.Start(importPath: Samples.Packs, realAcServer: true,
            config: new() { ["Vroomserv:AcServerPath"] = missing });
        var id = (int)(await app.Events())[0]["id"]!;

        var refused = await app.Admin.Post($"/api/events/{id}/start", new { confirm = false }, HttpStatusCode.Conflict);
        Assert.Equal("The race server program is missing. Open Vroom Helper on the PC that has Assetto Corsa.",
            (string)refused!["message"]!);
        Assert.Equal("stopped", (string)(await app.Admin.Get("/api/race"))!["state"]!);
    }

    /// <summary>Set VROOMSERV_TEST_AC to an Assetto Corsa folder to run the real acServer through the app.</summary>
    [RealAcFact]
    public async Task The_real_race_server_starts_reports_and_stops()
    {
        var ac = Environment.GetEnvironmentVariable(RealAcFactAttribute.Variable)!;
        var exe = Path.Combine(ac, "server", OperatingSystem.IsWindows() ? "acServer.exe" : "acServer");
        await using var app = await TestApp.Start(realAcServer: true, config: new()
        {
            ["Vroomserv:AcServerPath"] = exe,
            ["Vroomserv:RacePort"] = "19610",
            ["Vroomserv:RaceHttpPort"] = "18091",
        });
        const string track = "ks_vallelunga", layout = "club_circuit", car = "ks_mazda_mx5_cup";
        await using var helper = await FakeHelper.Connect(app, new Shared.CatalogueUpload(
            [Samples.Car(car)],
            [new Shared.TrackInfo(track, track, true, 1, [new Shared.LayoutInfo(layout, layout, 20, null, null, null)])]));
        helper.OnRaceFiles = request =>
        {
            var zip = new MemoryStream();
            using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var path in RaceFiles.Expected(request.TrackId, request.LayoutId, request.CarIds).Keys)
                {
                    var file = Path.Combine(ac, path);
                    if (!File.Exists(file)) continue;
                    using var entry = archive.CreateEntry(path).Open();
                    entry.Write(File.ReadAllBytes(file));
                }
            return helper.Upload(request.TransferId, zip.ToArray());
        };
        var input = TestApp.Input("test race", track, layout, (car, 2)) with { Csp = new(false, 0) };
        Assert.Equal("0", input.Settings["SERVER.REGISTER_TO_LOBBY"]);
        input.Settings["SERVER.WELCOME_MESSAGE"] = "Welcome";
        var id = await app.Create(input, prepare: true);
        await app.WaitForState(id, "ready");

        await app.Admin.Post($"/api/events/{id}/start", new { confirm = false });
        var race = await Race(app, "running");
        Assert.Equal("qualify", (string)race["session"]!);
        Assert.Equal(2, (int)race["slots"]!);
        Assert.Equal(0, (int)race["driverCount"]!);
        Assert.InRange((int)race["secondsLeft"]!, 800, 900);

        await app.Admin.Post("/api/race/stop", new { confirm = false });
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        await Assert.ThrowsAnyAsync<Exception>(() => http.GetAsync("http://127.0.0.1:18091/INFO"));
    }
}

public sealed class RealAcFactAttribute : FactAttribute
{
    public const string Variable = "VROOMSERV_TEST_AC";

    public RealAcFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable))) Skip = Variable + " is not set.";
    }
}
