using System.Net;
using Vroomserv.Server.Events;

namespace Vroomserv.Server.Tests;

public class EventTests
{
    private static async Task<(TestApp, FakeHelper)> Start()
    {
        var app = await TestApp.Start();
        return (app, await FakeHelper.Connect(app, Samples.Catalogue()));
    }

    [Fact]
    public async Task The_generated_files_have_the_shape_of_a_real_server()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        var input = TestApp.Input(cars: [("car_a", 4), ("car_b", 2)]);
        input.Cars[0] = input.Cars[0] with { Skins = ["green"] };
        var id = await app.Create(input);

        var text = File.ReadAllText(app.EventFile(id, "cfg", "server_cfg.ini"));
        Assert.Equal(text.Count(c => c == '\n'), text.Split("\r\n").Length - 1);
        var ini = IniFile.Parse(text);
        var server = ini["SERVER"];
        Assert.Equal("car_a;car_b", server.Get("CARS"));
        Assert.Equal("6", server.Get("MAX_CLIENTS"));
        Assert.Equal("csp/2000/../D/../harbor_loop", server.Get("TRACK"));
        Assert.Equal("0", server.Get("SUN_ANGLE"));
        Assert.Equal("0", server.Get("REGISTER_TO_LOBBY"));
        Assert.False(server.Has("PASSWORD"));
        Assert.Null(ini.Find("PRACTICE"));
        Assert.Null(ini.Find("BOOK"));
        Assert.Equal("15", ini["QUALIFY"].Get("TIME"));
        Assert.Equal("7", ini["RACE"].Get("LAPS"));
        Assert.Equal("85", ini["DYNAMIC_TRACK"].Get("SESSION_START"));
        Assert.Equal("3_clear", ini["WEATHER_0"].Get("GRAPHICS"));

        var entries = IniFile.Parse(File.ReadAllText(app.EventFile(id, "cfg", "entry_list.ini")));
        Assert.Equal(6, entries.Sections.Count);
        Assert.Equal(["green", "red", "blue", "red"], entries.Sections.Take(4).Select(s => s.Get("SKIN")));
        Assert.All(entries.Sections, s => Assert.Equal("0", s.Get("BALLAST")));
    }

    [Fact]
    public async Task Booking_time_of_day_and_custom_weather_are_written_the_way_acServer_reads_them()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        var usual = TestApp.Input();
        var input = usual with
        {
            TimeOfDay = "20:30",
            Weathers = [usual.Weathers[0] with { CspType = 17 }],
            Sessions = usual.Sessions with { Booking = new(true, 5) },
        };
        input.Settings["DYNAMIC_TRACK.ENABLED"] = "0";
        var id = await app.Create(input);

        var ini = IniFile.Parse(File.ReadAllText(app.EventFile(id, "cfg", "server_cfg.ini")));
        Assert.Equal("3_clear_type=17_time=73800_mult=1", ini["WEATHER_0"].Get("GRAPHICS"));
        Assert.Equal("80", ini["SERVER"].Get("SUN_ANGLE"));
        Assert.Equal("5", ini["BOOK"].Get("TIME"));
        Assert.Equal("0", ini["SERVER"].Get("PICKUP_MODE_ENABLED"));
        Assert.Null(ini.Find("DYNAMIC_TRACK"));
    }

    [Fact]
    public async Task Text_cannot_add_lines_to_the_ini_files_and_content_is_checked()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        var good = TestApp.Input();

        var bad = new List<EventInput>
        {
            good with { Name = "x\r\nADMIN_PASSWORD=1" },
            good with { Settings = new(good.Settings) { ["SERVER.PASSWORD"] = "a\nb" } },
            good with { Settings = new(good.Settings) { ["SERVER.WELCOME_MESSAGE"] = "a\r\n[RACE]" } },
            good with { Settings = new(good.Settings) { ["SERVER.UDP_PLUGIN_ADDRESS"] = "1" } },
            good with { Settings = new(good.Settings) { ["SERVER.FUEL_RATE"] = "lots" } },
            good with { Cars = [new("car_a", 1, ["red\nTEAM=x"])] },
            good with { Cars = [new("car_a;car_b", 1, null)] },
            good with { Cars = [new("../car_a", 1, null)] },
            good with { Cars = [new("car_unknown", 1, null)] },
            good with { Cars = [new("car_broken", 1, null)] },
            good with { Cars = [new("car_a", 41, null)] },
            good with { Cars = [new("car_a", 0, null)] },
            good with { TrackId = "track_without_layouts" },
            good with { LayoutId = "nowhere" },
            good with { Weathers = [good.Weathers[0] with { Graphics = "3_clear\nX=1" }] },
            good with { TimeOfDay = "23:00" },
        };
        foreach (var input in bad)
            await app.Admin.Post("/api/events", input, HttpStatusCode.BadRequest);
        await app.Admin.Post("/api/events", new { name = "half" }, HttpStatusCode.BadRequest);
        Assert.Empty(await app.Events());
    }

    [Fact]
    public async Task Only_the_owner_or_admin_changes_an_event_and_copies_do_not_leak_secrets()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        using var sam = await app.AddDriver("sam");
        using var kim = await app.AddDriver("kim");
        var input = TestApp.Input();
        input.Settings["SERVER.ADMIN_PASSWORD"] = "top-secret";
        var id = await app.Create(input, by: sam);

        var seen = await kim.Get($"/api/events/{id}");
        Assert.False((bool)seen!["canEdit"]!);
        Assert.False(seen["input"]!["settings"]!.AsObject().ContainsKey("SERVER.ADMIN_PASSWORD"));
        await kim.Send(HttpMethod.Put, $"/api/events/{id}", input, HttpStatusCode.Forbidden);
        await kim.Send(HttpMethod.Delete, $"/api/events/{id}", expect: HttpStatusCode.Forbidden);

        var copy = await kim.Post($"/api/events/{id}/duplicate");
        Assert.Equal("kim", (string)copy!["ownerName"]!);
        Assert.Equal("", (string)copy["input"]!["settings"]!["SERVER.ADMIN_PASSWORD"]!);
        Assert.DoesNotContain("top-secret",
            File.ReadAllText(app.EventFile((int)copy["id"]!, "cfg", "server_cfg.ini")));

        await app.Admin.Send(HttpMethod.Put, $"/api/events/{id}", input);
        await sam.Send(HttpMethod.Delete, $"/api/events/{id}", expect: HttpStatusCode.NoContent);
    }

    [Theory]
    [MemberData(nameof(Samples.Sets), MemberType = typeof(Samples))]
    public void The_schema_covers_every_setting_of_the_samples(string set, int count)
    {
        Assert.Equal(count, Samples.ServerConfigs(set).Count());
        // Written by the app itself from other fields of the event, or fixed by the configuration.
        string[] elsewhere = ["NAME", "TRACK", "CONFIG_TRACK", "CARS", "MAX_CLIENTS", "SUN_ANGLE", "UDP_PORT", "TCP_PORT",
            "HTTP_PORT", "SLEEP_TIME", "NUM_THREADS", "UDP_PLUGIN_LOCAL_PORT"];
        foreach (var ini in Samples.ServerConfigs(set))
            foreach (var section in ini.Sections.Where(s => s.Name is "SERVER" or "DYNAMIC_TRACK"))
            {
                var keys = section.Name == "SERVER" ? ServerKeys(section) : ["SESSION_START", "RANDOMNESS", "LAP_GAIN", "SESSION_TRANSFER"];
                Assert.All(keys.Except(elsewhere), k => Assert.Contains(section.Name + "." + k, SettingsSchema.Fields.Keys));
            }

        static IEnumerable<string> ServerKeys(IniFile.Section section)
        {
            var writer = new System.Text.StringBuilder();
            section.Write(writer);
            return writer.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1)
                .Select(l => l[..l.IndexOf('=')]);
        }
    }
}
