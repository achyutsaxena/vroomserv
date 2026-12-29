using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Vroomserv.Server.Data;
using Vroomserv.Server.Events;
using Vroomserv.Server.HelperLink;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

/// <summary>Several people, each with their own PC and library.</summary>
public class SharedLibraryTests
{
    private static TrackInfo Harbor => Samples.Track("harbor_loop", [""]);

    private static async Task Off(TestApp app, FakeHelper helper)
    {
        await helper.Disconnect();
        await TestApp.Until(() => !app.Service<HelperConnection>().IsConnected(helper.UserId));
    }

    private static async Task<JsonNode> Plan(Browser by, int id) => (await by.Get($"/api/events/{id}/downloads"))!;

    private static string[] Ids(JsonNode? items) => items!.AsArray().Select(i => (string)i!["id"]!).ToArray();

    [Fact]
    public async Task Two_helpers_are_connected_at_once_and_neither_answers_the_others_transfer()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        await using var admin = await FakeHelper.Connect(app, Samples.Library([Samples.Car("car_a")], Harbor));
        await using var other = await FakeHelper.Connect(app, Samples.Library([Samples.Car("car_b")]), user: sam);

        var people = (await sam.Get("/api/helper/people"))!.AsArray();
        Assert.Equal(["admin", "sam"], people.Select(p => (string)p!["username"]!));
        Assert.All(people, p => Assert.True((bool)p!["connected"]!));
        Assert.Equal(1, (int)(await sam.Get("/api/helper/status"))!["carCount"]!);
        Assert.Equal(2, (await sam.Get("/api/catalogue"))!["cars"]!.AsArray().Count);

        var answered = new TaskCompletionSource();
        other.OnMods = async r =>
        {
            Assert.Equal(HttpStatusCode.NotFound, await admin.Upload(r.TransferId, [9, 9]));
            Assert.Equal(HttpStatusCode.NotFound, (await admin.Fail(r.TransferId, "not mine")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, await other.Upload(r.TransferId, [4, 5]));
            answered.SetResult();
        };
        using var response = await app.Admin.Http.GetAsync("/api/downloads/cars/car_b");
        Assert.Equal([4, 5], await response.Content.ReadAsByteArrayAsync());
        await answered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(admin.ModRequests);

        // One person's PC going away leaves the other connected, and the library stays, offline.
        await Off(app, other);
        Assert.True((bool)(await app.Admin.Get("/api/helper/status"))!["connected"]!);
        Assert.False((bool)(await sam.Get("/api/helper/status"))!["connected"]!);
        await app.Admin.Get("/api/downloads/cars/car_b", HttpStatusCode.ServiceUnavailable);
        Assert.Equal(2, (await sam.Get("/api/catalogue"))!["cars"]!.AsArray().Count);
    }

    [Fact]
    public async Task Removing_a_user_drops_the_connection_the_pairing_and_the_library()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        await using var other = await FakeHelper.Connect(app, Samples.Library([Samples.Car("car_a")]), user: sam);
        var version = Samples.Car("car_a").Version;
        Assert.True(Directory.Exists(Path.Combine(app.DataPath, "race-files", version)));
        var shared = (await app.Admin.Get("/api/users"))!.AsArray().Single(u => (string)u!["username"]! == "sam")!;
        Assert.Equal(1, (int)shared["sharing"]!["carCount"]!);

        await app.Admin.Send(HttpMethod.Delete, $"/api/users/{other.UserId}", expect: HttpStatusCode.NoContent);

        Assert.False(app.Service<HelperConnection>().IsConnected(other.UserId));
        Assert.Empty((await app.Admin.Get("/api/catalogue"))!["cars"]!.AsArray());
        Assert.Empty((await app.Admin.Get("/api/helper/people"))!.AsArray());
        Assert.False(Directory.Exists(Path.Combine(app.DataPath, "race-files", version)));
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await other.Http.PutAsync(HelperProtocol.ThumbsPath + new string('a', 40), null)).StatusCode);
    }

    [Fact]
    public async Task The_admin_disconnects_anyone()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        await using var other = await FakeHelper.Connect(app, Samples.Library([Samples.Car("car_a")]), user: sam);

        await app.Admin.Post($"/api/helper/disconnect/{other.UserId}", null, HttpStatusCode.NoContent);

        var status = (await sam.Get("/api/helper/status"))!;
        Assert.False((bool)status["paired"]!);
        Assert.False((bool)status["connected"]!);
        Assert.Null((await app.Admin.Get("/api/users"))!.AsArray()
            .Single(u => (string)u!["username"]! == "sam")!["sharing"]);
    }

    [Fact]
    public async Task An_old_helper_is_told_to_update()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        var token = await FakeHelper.Pair(app, sam);
        using var old = new HttpClient { BaseAddress = app.Address };
        foreach (var url in new[] { HelperProtocol.PairPath, HelperProtocol.CataloguePath,
            HelperProtocol.HubPath + "/negotiate?negotiateVersion=1" })
            Assert.Equal((HttpStatusCode)426, (await old.PostAsJsonAsync(url, new PairRequest("ABCDEFGH"))).StatusCode);
        Assert.False((bool)(await sam.Get("/api/helper/status"))!["updateNeeded"]!);

        old.DefaultRequestHeaders.Add(HelperProtocol.TokenHeader, token);
        old.DefaultRequestHeaders.Add(HelperProtocol.VersionHeader, "1");
        var refused = await old.PostAsync(HelperProtocol.HubPath + "/negotiate?negotiateVersion=1", null);
        Assert.Equal((HttpStatusCode)426, refused.StatusCode);
        Assert.Contains("too old", await refused.Content.ReadAsStringAsync());
        Assert.True((bool)(await sam.Get("/api/helper/status"))!["updateNeeded"]!);

        await using var updated = await FakeHelper.Connect(app, null, token, user: sam);
        Assert.False((bool)(await sam.Get("/api/helper/status"))!["updateNeeded"]!);
    }

    [Fact]
    public async Task An_event_mixing_two_libraries_is_made_and_ready_with_every_pc_off()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        using var kim = await app.AddDriver("kim");   // never has a helper
        await using var admin = await FakeHelper.Connect(app, Samples.Library([Samples.Car("car_a")], Harbor));
        await using var other = await FakeHelper.Connect(app,
            Samples.Library([Samples.Car("car_b")]), user: sam);
        await Off(app, admin);
        await Off(app, other);

        var id = await app.Create(TestApp.Input(), prepare: true, by: kim);
        var ready = await app.WaitForState(id, "ready");

        Assert.Equal(Harbor.Version, (string)ready["input"]!["trackVersion"]!);
        Assert.Equal(Samples.Car("car_b").Version, (string)ready["input"]!["cars"]![1]!["version"]!);
        Assert.True(File.Exists(app.EventFile(id, "content", "cars", "car_b", "data.acd")));
        await kim.Post($"/api/events/{id}/start", new { confirm = false });

        var bad = TestApp.Input() with { TrackVersion = new string('0', 64) };
        await app.Admin.Post("/api/events", bad, HttpStatusCode.BadRequest);
        await app.Admin.Post("/api/events", bad with { TrackVersion = "../x" }, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_same_id_in_two_versions_is_two_entries_and_the_owners_own_is_the_default()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        using var kim = await app.AddDriver("kim");
        var mine = Samples.Car("car_a", skins: ["red"]);
        var theirs = Samples.Changed("car_a", "sam's data", "blue");
        await using var admin = await FakeHelper.Connect(app, Samples.Library([mine], Harbor));
        await using var other = await FakeHelper.Connect(app, Samples.Library([theirs], Harbor), user: sam);

        var catalogue = (await app.Admin.Get("/api/catalogue"))!;
        var cars = catalogue["cars"]!.AsArray();
        Assert.Equal([mine.Version, theirs.Version], cars.Select(c => (string)c!["version"]!));
        Assert.Equal(2, catalogue["tracks"]![0]!["owners"]!.AsArray().Count);
        var skins = (await app.Admin.Get($"/api/catalogue/cars/car_a/skins?version={theirs.Version}"))!.AsArray();
        Assert.Equal("blue", (string)skins.Single()!["id"]!);

        var input = TestApp.Input(cars: [("car_a", 1)]);
        async Task<string> VersionFor(Browser by) =>
            (string)(await by.Post("/api/events", input))!["input"]!["cars"]![0]!["version"]!;
        Assert.Equal(theirs.Version, await VersionFor(sam));
        Assert.Equal(mine.Version, await VersionFor(kim));   // the admin's, for someone without one

        var id = await app.Create(input with { Cars = [input.Cars[0] with { Version = theirs.Version }] }, prepare: true);
        await app.WaitForState(id, "ready");
        Assert.Equal("sam's data", File.ReadAllText(app.EventFile(id, "content", "cars", "car_a", "data.acd")));

        // Sam has this version, the admin has another one.
        var different = (await app.Event(id))["different"]!.AsArray().Single()!;
        Assert.Equal(("car", "car_a", theirs.Version),
            ((string)different["kind"]!, (string)different["id"]!, (string)different["version"]!));
        Assert.Empty((await sam.Get($"/api/events/{id}"))!["different"]!.AsArray());
    }

    [Fact]
    public async Task A_mod_changed_after_the_event_was_ready_can_be_switched_to_the_new_version()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        var (before, after) = (Samples.Car("car_a"), Samples.Changed("car_a", "patched"));
        await using var admin = await FakeHelper.Connect(app, Samples.Library([], Harbor));
        await using var other = await FakeHelper.Connect(app, Samples.Library([before]), user: sam);
        var id = await app.Create(TestApp.Input(cars: [("car_a", 1)]), prepare: true);
        await app.WaitForState(id, "ready");

        await other.SendCatalogue(Samples.Library([after]));

        var stale = await app.Event(id);
        var outdated = stale["outdated"]!.AsArray().Single()!;
        Assert.Equal(("car_a", other.UserId, true),
            ((string)outdated["id"]!, (int)outdated["changedBy"]!, (bool)outdated["hasNew"]!));
        Assert.Equal("ready", (string)stale["state"]!);
        Assert.False(Directory.Exists(Path.Combine(app.DataPath, "race-files", before.Version)));
        Assert.Equal("car_a", File.ReadAllText(app.EventFile(id, "content", "cars", "car_a", "data.acd")));
        // Trying again by hand keeps the files it has, and the version is kept through an edit.
        await app.Admin.Post($"/api/events/{id}/get-ready", null, HttpStatusCode.Accepted);
        var edited = await app.Admin.Send(HttpMethod.Put, $"/api/events/{id}",
            TestApp.Input("renamed", cars: [("car_a", 2)]));
        Assert.Equal("ready", (string)edited!["state"]!);
        Assert.Equal(before.Version, (string)edited["input"]!["cars"]![0]!["version"]!);
        var plan = await Plan(app.Admin, id);
        Assert.Contains("car_a", Ids(plan["missing"]));

        await sam.Post($"/api/events/{id}/use-new-versions", null, HttpStatusCode.Forbidden);
        await app.Admin.Post($"/api/events/{id}/use-new-versions");
        var ready = await app.WaitForState(id, "ready");
        Assert.Empty(ready["outdated"]!.AsArray());
        Assert.Equal(after.Version, (string)ready["input"]!["cars"]![0]!["version"]!);
        Assert.Equal("patched", File.ReadAllText(app.EventFile(id, "content", "cars", "car_a", "data.acd")));

        await app.Admin.Post("/api/helper/disconnect/" + other.UserId, null, HttpStatusCode.NoContent);
        Assert.False((bool)(await app.Event(id))["outdated"]![0]!["hasNew"]!);
    }

    [Fact]
    public async Task Downloads_come_from_one_person_or_several_and_leave_out_what_the_downloader_has()
    {
        await using var app = await TestApp.Start();
        using var sam = await app.AddDriver("sam");
        using var alex = await app.AddDriver("alex");
        using var kim = await app.AddDriver("kim");   // no library
        var (a, b) = (Samples.Car("car_a"), Samples.Car("car_b"));
        await using var admin = await FakeHelper.Connect(app, Samples.Library([a], Harbor));
        await using var second = await FakeHelper.Connect(app, Samples.Library([a, b], Harbor), user: sam);
        await using var third = await FakeHelper.Connect(app, Samples.Library([b]), user: alex);
        var id = await app.Create(TestApp.Input());

        // Sam has everything, so kim gets one zip.
        var one = await Plan(kim, id);
        var part = one["parts"]!.AsArray().Single()!;
        Assert.Equal("sam", (string)part["username"]!);
        Assert.Equal(["harbor_loop", "car_a", "car_b"], Ids(part["items"]));
        Assert.Empty(one["have"]!.AsArray());
        using (var response = await kim.Http.GetAsync($"/api/downloads/events/{id}?from={second.UserId}"))
            await response.Content.ReadAsByteArrayAsync();
        Assert.Equal([a.Version, b.Version], second.ModRequests.Single().Items.Skip(1).Select(i => i.Version));

        // The admin only lacks car_b.
        var mine = await Plan(app.Admin, id);
        Assert.Equal(["harbor_loop", "car_a"], Ids(mine["have"]));
        Assert.Equal(["car_b"], Ids(mine["parts"]![0]!["items"]));

        // With sam off, it takes two zips.
        await Off(app, second);
        var two = (await Plan(kim, id))["parts"]!.AsArray();
        Assert.Equal(["admin", "alex"], two.Select(p => (string)p!["username"]!));
        Assert.All(two, p => Assert.True((bool)p!["online"]!));
        var gone = await kim.Get($"/api/downloads/events/{id}?from={second.UserId}", HttpStatusCode.Conflict);
        Assert.Equal("planChanged", (string)gone!["code"]!);

        // What only offline people have is still listed, and refused when asked for.
        await Off(app, third);
        var offline = (await Plan(kim, id))["parts"]!.AsArray();
        Assert.Equal([(true, "admin"), (false, "sam")],
            offline.Select(p => ((bool)p!["online"]!, (string)p["username"]!)));
        await kim.Get($"/api/downloads/events/{id}?from={second.UserId}", HttpStatusCode.ServiceUnavailable);
        await kim.Get($"/api/downloads/cars/car_a?version={new string('0', 64)}", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Race_files_are_checked_before_they_are_kept()
    {
        await using var app = await TestApp.Start();
        await using var helper = await FakeHelper.Connect(app, null, setUp: h => h.Sends = false);
        var good = new byte[] { 1, 2, 3 };
        var car = Samples.Car("car_a") with { Version = Samples.Version(("data.acd", good)) };
        var track = Harbor with { Version = Samples.Version(("data/surfaces.ini", [7])) };
        var result = await helper.SendCatalogue(Samples.Library([car], track));
        Assert.Equal([Samples.GameVersion(), car.Version, track.Version], result.MissingFiles);

        Assert.Equal(HttpStatusCode.BadRequest, await helper.SendFiles(car.Version, FakeHelper.Zip(("data.acd", [4]))));
        Assert.Equal(HttpStatusCode.BadRequest, await helper.SendFiles(car.Version, [1, 2, 3]));
        foreach (var path in new[] { "../data.acd", "content/data.acd", "skin.dds" })
            Assert.Equal(HttpStatusCode.BadRequest, await helper.SendFiles(car.Version, FakeHelper.Zip((path, good))));
        foreach (var path in new[] { "../../evil.ini", "data/../../surfaces.ini", "../data/surfaces.ini",
            "C:/surfaces.ini", "data/other.ini", "models_..\\..\\x.ini" })
            Assert.Equal(HttpStatusCode.BadRequest, await helper.SendFiles(track.Version, FakeHelper.Zip((path, [7]))));
        Assert.Equal(HttpStatusCode.NotFound,
            await helper.SendFiles(new string('0', 64), FakeHelper.Zip(("data.acd", good))));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge,
            await helper.SendFiles(car.Version, new byte[RaceFileStore.MaxItemBytes + 1]));
        // Small on the wire, too large unpacked.
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await helper.SendFiles(car.Version,
            FakeHelper.Zip(("data.acd", new byte[RaceFileStore.MaxItemBytes + 1]))));
        var files = Path.Combine(app.DataPath, "race-files");
        Assert.False(Directory.Exists(files));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(app.DataPath, "tmp")));

        app.Service<RaceFileStore>().MaxLibraryBytes = 3;
        Assert.Equal(HttpStatusCode.NoContent, await helper.SendFiles(car.Version));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await helper.SendFiles(track.Version));
        Assert.Equal(good, File.ReadAllBytes(Path.Combine(files, car.Version, "data.acd")));
        Assert.Single(Directory.GetDirectories(files));
    }

    [Fact]
    public async Task A_database_of_the_earlier_version_is_upgraded_with_its_pairing_event_and_catalogue()
    {
        const string token = "the-token-of-the-old-helper";
        var input = TestApp.Input("old event");
        // Stored JSON from before versions existed.
        var json = JsonSerializer.SerializeToNode(input, JsonSerializerOptions.Web)!.AsObject();
        json.Remove("trackVersion");
        foreach (var car in json["cars"]!.AsArray()) car!.AsObject().Remove("version");

        async Task Old(string dataPath)
        {
            var options = new DbContextOptionsBuilder<AppDb>()
                .UseSqlite($"Data Source={Path.Combine(dataPath, "vroomserv.db")}").Options;
            await using var db = new AppDb(options);
            await db.GetService<IMigrator>().MigrateAsync("Initial");
            var password = new PasswordHasher<User>().HashPassword(null!, TestApp.SetupPassword);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO Users (Username, PasswordHash, Role, MustChangePassword, SecurityStamp)
                VALUES ('admin', {password}, 0, 1, 'stamp')
                """);
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO Events (Name, OwnerId, State, WaitingForHelper, Imported, InputJson, Slots, CreatedAt)
                VALUES ('old event', 1, 0, 1, 0, {json.ToJsonString()}, 5, '2026-12-25 10:00:00')
                """);
            await db.Database.ExecuteSqlAsync($"INSERT INTO HelperPairings (TokenHash) VALUES ('older')");
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO HelperPairings (TokenHash) VALUES ({HelperConnection.Hash(token)})");

            Directory.CreateDirectory(Path.Combine(dataPath, "events", "1", "cfg"));

            var catalogue = Samples.Catalogue();
            var cars = JsonSerializer.SerializeToNode(catalogue.Cars, JsonSerializerOptions.Web)!.AsArray();
            var tracks = JsonSerializer.SerializeToNode(catalogue.Tracks, JsonSerializerOptions.Web)!.AsArray();
            foreach (var item in cars.Concat(tracks)) item!.AsObject().Remove("version");
            File.WriteAllText(Path.Combine(dataPath, "catalogue.json"), new JsonObject
            {
                ["updatedAt"] = "2026-12-25T10:00:00Z", ["cars"] = cars, ["tracks"] = tracks,
            }.ToJsonString());
        }

        await using var app = await TestApp.Start(before: Old);

        await using (var db = await app.Service<IDbContextFactory<AppDb>>().CreateDbContextAsync())
        {
            var pairing = await db.HelperPairings.SingleAsync();
            Assert.Equal((1, HelperConnection.Hash(token)), (pairing.UserId, pairing.TokenHash));
        }
        Assert.False(File.Exists(Path.Combine(app.DataPath, "catalogue.json")));
        var status = (await app.Admin.Get("/api/helper/status"))!;
        Assert.True((bool)status["paired"]!);
        Assert.True((int)status["carCount"]! > 0);
        Assert.Equal("", (string)(await app.Admin.Get("/api/catalogue"))!["cars"]![0]!["version"]!);
        var kept = await app.Event(1);
        Assert.True((bool)kept["waitingForFiles"]!);
        Assert.Null(kept["input"]!["trackVersion"]);
        Assert.Empty(kept["outdated"]!.AsArray());

        // The new helper, with the old token, sends versions and files: the event gets ready by itself.
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue(), token);
        var ready = await app.WaitForState(1, "ready");
        Assert.Equal(Harbor.Version, (string)ready["input"]!["trackVersion"]!);
        Assert.Equal([Samples.Car("car_a", skins: ["red", "blue", "green"]).Version, Samples.Car("car_b").Version],
            ready["input"]!["cars"]!.AsArray().Select(c => (string)c!["version"]!));
        Assert.Empty(ready["different"]!.AsArray());
    }

    [Fact]
    public async Task Getting_an_old_or_imported_event_ready_records_its_versions_and_leaving_it_alone_does_not()
    {
        await using var app = await TestApp.Start(importPath: Samples.Packs);
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue());
        var events = await app.Events();
        var (again, alone) = ((int)events[0]["id"]!, (int)events[1]["id"]!);
        Assert.Null((await app.Event(again))["input"]!["trackVersion"]);

        await app.Admin.Post($"/api/events/{again}/get-ready", null, HttpStatusCode.Accepted);
        var input = (await app.WaitForState(again, "ready"))["input"]!;

        Assert.NotNull(input["trackVersion"]);
        Assert.All(input["cars"]!.AsArray(), c => Assert.NotNull(c!["version"]));
        var kept = (await app.Event(alone))["input"]!;
        Assert.Null(kept["trackVersion"]);
        Assert.All(kept["cars"]!.AsArray(), c => Assert.Null(c!["version"]));
    }

    [Fact]
    public async Task Many_race_files_give_few_notices_and_one_after_the_last()
    {
        await using var app = await TestApp.Start();
        await using var helper = await FakeHelper.Connect(app, null, setUp: h => h.Sends = false);
        var cars = Enumerable.Range(0, 40).Select(i => Samples.Car("many_" + i)).ToArray();
        var missing = (await helper.SendCatalogue(Samples.Library(cars))).MissingFiles!;
        var notices = 0;
        await using var live = await app.Admin.Listen();
        live.On("helperChanged", () => { Interlocked.Increment(ref notices); });

        var time = System.Diagnostics.Stopwatch.StartNew();
        foreach (var version in missing.SkipLast(1)) await helper.SendFiles(version);
        await TestApp.Until(() => notices > 0);
        await Task.Delay(200);
        var before = notices;
        await helper.SendFiles(missing[^1]);

        await TestApp.Until(() => notices > before);
        Assert.InRange(notices, 2, 2 + (int)time.Elapsed.TotalSeconds);
    }
}
