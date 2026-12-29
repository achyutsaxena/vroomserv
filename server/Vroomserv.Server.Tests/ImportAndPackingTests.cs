using System.Text.Json.Nodes;
using Vroomserv.Server.Events;

namespace Vroomserv.Server.Tests;

public class ImportAndPackingTests
{
    private static Dictionary<string, byte[]> Files(string folder, params string[] parts) => parts
        .Select(p => Path.Combine(folder, p)).Where(Directory.Exists)
        .SelectMany(p => Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories))
        .ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllBytes);

    private static void Same(Dictionary<string, byte[]> expected, Dictionary<string, byte[]> actual)
    {
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (name, bytes) in expected)
            Assert.True(bytes.AsSpan().SequenceEqual(actual[name]), name + " differs");
    }

    [Theory]
    [MemberData(nameof(Samples.Sets), MemberType = typeof(Samples))]
    public async Task Every_sample_folder_is_imported_once_as_a_ready_event_without_changing_anything(string set, int count)
    {
        var packs = Samples.PacksOf(set);
        var before = Files(packs, ".");
        await using var app = await TestApp.Start(importPath: packs);
        var events = await app.Events();

        Assert.Equal(count, events.Count);
        Assert.All(events, e =>
        {
            Assert.Equal("ready", (string)e["state"]!);
            Assert.True((bool)e["imported"]!);
            Assert.Null(e["ownerName"]);
        });
        foreach (var e in events)
        {
            var folder = Path.Combine(packs, (string)e["name"]!);
            // The slots are the server's own limit, even when the entry list has fewer cars.
            var server = IniFile.Parse(File.ReadAllText(Path.Combine(folder, "cfg", "server_cfg.ini")))["SERVER"];
            Assert.Equal(server.Get("MAX_CLIENTS"), e["slots"]!.ToString());
            Same(Files(folder, "cfg", "content", "system"), Files(app.EventFile((int)e["id"]!), "cfg", "content", "system"));
        }
        Same(before, Files(packs, "."));

        // Deleted events stay deleted, and nothing is imported twice.
        await app.Admin.Send(HttpMethod.Delete, $"/api/events/{(int)events[0]["id"]!}",
            expect: System.Net.HttpStatusCode.NoContent);
        await app.Restart();
        Assert.Equal(count - 1, (await app.Events()).Count);
    }

    [Theory]
    [MemberData(nameof(Samples.Sets), MemberType = typeof(Samples))]
    public async Task Every_imported_event_can_be_saved_again_as_it_is(string set, int count)
    {
        await using var app = await TestApp.Start(importPath: Samples.PacksOf(set));
        Assert.Equal(count, (await app.Events()).Count);
        foreach (var e in await app.Events())
        {
            var id = (int)e["id"]!;
            var input = (await app.Event(id))["input"]!;
            var saved = await app.Admin.Send(HttpMethod.Put, $"/api/events/{id}?prepare=true", input);
            Assert.Equal("ready", (string)saved!["state"]!);
            Assert.Equal((int)e["slots"]!, (int)saved["slots"]!);
        }
    }

    [Fact]
    public async Task A_missing_import_folder_is_fine()
    {
        await using var app = await TestApp.Start(importPath: Path.Combine(Path.GetTempPath(), "no-such-folder"));
        Assert.Empty(await app.Events());
    }

    [Theory]
    [MemberData(nameof(Samples.Sets), MemberType = typeof(Samples))]
    public async Task Getting_ready_reproduces_the_track_and_system_files_of_all_samples_byte_for_byte(string set, int total)
    {
        await using var app = await TestApp.Start(importPath: Samples.PacksOf(set));
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue(set));

        var events = await app.Events();
        foreach (var e in events)
        {
            var id = (int)e["id"]!;
            // Emptied first, so that what is compared was really written by getting ready.
            Directory.Delete(app.EventFile(id, "content"), true);
            Directory.Delete(app.EventFile(id, "system"), true);
            await app.Admin.Post($"/api/events/{id}/get-ready", null, System.Net.HttpStatusCode.Accepted);
            var done = await app.WaitForEvent(id, x => (string)x["state"]! != "preparing");
            Assert.Null(done["problem"]);
            Assert.Equal("ready", (string)done["state"]!);

            var folder = Path.Combine(Samples.PacksOf(set), (string)e["name"]!);
            var actual = Files(app.EventFile(id), "content", "system");
            var cars = actual.Keys.Where(k => k.StartsWith("content/cars/")).ToList();
            Assert.Equal((await app.Event(id))["input"]!["cars"]!.AsArray().Count, cars.Count);
            cars.ForEach(k => actual.Remove(k));
            Same(Files(folder, "content", "system"), actual);
            Same(Files(folder, "cfg"), Files(app.EventFile(id), "cfg"));
        }
        Assert.Equal(total, events.Count);
    }

    [Fact]
    public async Task Editing_an_imported_event_keeps_what_the_app_does_not_know_and_stays_ready()
    {
        var import = Path.Combine(Path.GetTempPath(), "vroomserv-import-" + Guid.NewGuid().ToString("N"));
        var sample = Directory.GetDirectories(Samples.Packs).Order().First();
        FileTree.Copy(sample, Path.Combine(import, "old server"));
        var cfg = Path.Combine(import, "old server", "cfg", "server_cfg.ini");
        File.WriteAllText(cfg, File.ReadAllText(cfg).Replace("[SERVER]\r\n", "[SERVER]\r\nSOME_UNKNOWN_KEY=7\r\n") +
            "[EXTRA_SECTION]\r\nA=1\r\n");
        var entries = File.ReadAllText(Path.Combine(import, "old server", "cfg", "entry_list.ini"));

        await using var app = await TestApp.Start(importPath: import);
        var id = (int)(await app.Events()).Single()["id"]!;
        var input = (await app.Event(id))["input"]!;
        input["settings"]!["SERVER.FUEL_RATE"] = "150";

        // No catalogue at all: unchanged content is still accepted.
        var saved = await app.Admin.Send(HttpMethod.Put, $"/api/events/{id}?prepare=true", input);
        Assert.Equal("ready", (string)saved!["state"]!);
        var written = File.ReadAllText(app.EventFile(id, "cfg", "server_cfg.ini"));
        Assert.Contains("SOME_UNKNOWN_KEY=7\r\n", written);
        Assert.Contains("[EXTRA_SECTION]\r\nA=1\r\n", written);
        Assert.Contains("FUEL_RATE=150\r\n", written);
        Assert.Equal(entries, File.ReadAllText(app.EventFile(id, "cfg", "entry_list.ini")));

        input["csp"]!["required"] = false;
        saved = await app.Admin.Send(HttpMethod.Put, $"/api/events/{id}", input);
        Assert.Equal("draft", (string)saved!["state"]!);
        Directory.Delete(import, true);
    }

    [Fact]
    public async Task Ports_come_from_the_configuration_when_an_imported_event_starts()
    {
        await using var app = await TestApp.Start(importPath: Samples.Packs, config: new()
        {
            ["Vroomserv:RacePort"] = "19600",
            ["Vroomserv:RaceHttpPort"] = "18081",
        });
        var id = (int)(await app.Events())[0]["id"]!;
        await app.Admin.Post($"/api/events/{id}/start", new { confirm = false });
        var server = IniFile.Parse(File.ReadAllText(app.EventFile(id, "cfg", "server_cfg.ini")))["SERVER"];
        Assert.Equal(("19600", "19600", "18081"), (server.Get("TCP_PORT"), server.Get("UDP_PORT"), server.Get("HTTP_PORT")));
    }
}
