using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Data;

namespace Vroomserv.Server.Tests;

/// <summary>The main feature: create an event, then press Start. Everything between happens by itself.</summary>
public class PreparingTests
{
    private static bool Waiting(JsonNode e) => (bool)e["waitingForFiles"]!;

    private static async Task StartsStraightAway(TestApp app, int id)
    {
        var race = await app.Admin.Post($"/api/events/{id}/start", new { confirm = false });
        Assert.Contains((string)race!["state"]!, new[] { "starting", "running" });
    }

    private static async Task Off(TestApp app, FakeHelper helper)
    {
        await helper.Disconnect();
        await TestApp.Until(() => !app.Service<HelperLink.HelperConnection>().IsConnected(helper.UserId));
    }

    /// <summary>A library whose race files have not been sent yet, and those files' versions.</summary>
    private static async Task<(FakeHelper, List<string>)> Uploading(TestApp app)
    {
        var helper = await FakeHelper.Connect(app, null, setUp: h => h.Sends = false);
        var result = await helper.SendCatalogue(Samples.Catalogue());
        return (helper, result.MissingFiles!.ToList());
    }

    [Fact]
    public async Task A_new_event_becomes_ready_with_no_further_calls_and_no_pc_on()
    {
        await using var app = await TestApp.Start();
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue());
        await Off(app, helper);
        var id = await app.Create(TestApp.Input(), prepare: true);

        var ready = await app.WaitForState(id, "ready");
        Assert.False(Waiting(ready));
        Assert.True(File.Exists(app.EventFile(id, "content", "tracks", "csp", "harbor_loop", "data", "surfaces.ini")));
        Assert.True(File.Exists(app.EventFile(id, "content", "cars", "car_a", "data.acd")));
        await StartsStraightAway(app, id);
    }

    [Fact]
    public async Task While_a_first_upload_arrives_the_event_waits_and_holds_no_other_up()
    {
        await using var app = await TestApp.Start();
        var (helper, missing) = await Uploading(app);
        await using var _ = helper;

        var one = await app.Create(TestApp.Input("one"), prepare: true);
        var waiting = await app.Event(one);
        Assert.True(Waiting(waiting));
        Assert.Equal("draft", (string)waiting["state"]!);
        Assert.Null(waiting["problem"]);
        await app.Admin.Post($"/api/events/{one}/get-ready", null, HttpStatusCode.Accepted);
        await app.Admin.Post($"/api/events/{one}/start", new { confirm = false }, HttpStatusCode.Conflict);
        Assert.Equal(missing.Count, (int)(await app.Admin.Get("/api/helper/status"))!["filesLeft"]!);

        // Everything a second event needs arrives first: it is ready while the first one still waits.
        var library = Samples.Catalogue();
        var needed = new[]
        {
            library.GameVersion, library.Tracks.Single(t => t.Id == "harbor_loop").Version,
            library.Cars.Single(c => c.Id == "car_b").Version,
        };
        var two = await app.Create(TestApp.Input("two", cars: [("car_b", 2)]), prepare: true);
        foreach (var version in needed) Assert.Equal(HttpStatusCode.NoContent, await helper.SendFiles(version));
        await app.WaitForState(two, "ready");
        Assert.True(Waiting(await app.Event(one)));

        foreach (var version in missing.Except(needed)) await helper.SendFiles(version);
        await app.WaitForState(one, "ready");
        Assert.Equal(0, (int)(await app.Admin.Get("/api/helper/status"))!["filesLeft"]!);
        await StartsStraightAway(app, one);
    }

    [Fact]
    public async Task A_restart_keeps_waiting_events_and_prepares_preparing_ones_again()
    {
        await using var app = await TestApp.Start();
        var (helper, missing) = await Uploading(app);
        string token;
        int waiting, preparing;
        await using (helper)
        {
            token = helper.Token;
            var library = Samples.Catalogue();
            foreach (var version in new[] { library.GameVersion, library.Tracks.Single(t => t.Id == "harbor_loop").Version,
                library.Cars.Single(c => c.Id == "car_b").Version })
                await helper.SendFiles(version);
            waiting = await app.Create(TestApp.Input("waiting"), prepare: true);
            preparing = await app.Create(TestApp.Input("preparing", cars: [("car_b", 2)]));
            await using (var db = await app.Service<IDbContextFactory<AppDb>>().CreateDbContextAsync())
                await db.Events.Where(e => e.Id == preparing)
                    .ExecuteUpdateAsync(set => set.SetProperty(e => e.State, EventState.Preparing));
            await app.Restart();
        }

        await app.WaitForState(preparing, "ready");
        Assert.True(Waiting(await app.Event(waiting)));
        await using var back = await FakeHelper.Connect(app, Samples.Catalogue(), token);
        await app.WaitForState(waiting, "ready");
        await StartsStraightAway(app, waiting);
    }

    [Fact]
    public async Task A_real_failure_is_reported_and_not_retried()
    {
        await using var app = await TestApp.Start();
        var noSurfaces = Samples.Version(("models.ini", [1]));
        var noData = Samples.Version(("data.acd", [9]));
        await using var helper = await FakeHelper.Connect(app, null, setUp: h => h.Sends = false);
        var library = Samples.Library([Samples.Car("car_a"), Samples.Car("car_b") with { Version = noData }],
            Samples.Track("harbor_loop", [""]) with { Version = noSurfaces });
        foreach (var version in (await helper.SendCatalogue(library)).MissingFiles!) await helper.SendFiles(version);

        var id = await app.Create(TestApp.Input(), prepare: true);
        var failed = await app.WaitForEvent(id, e => e["problem"] is not null);
        Assert.Equal("harbor_loop has no data/surfaces.ini, so the race server cannot use it.", (string)failed["problem"]!);
        Assert.Equal("draft", (string)failed["state"]!);
        Assert.False(Waiting(failed));
    }

    [Fact]
    public async Task A_version_that_goes_away_while_waited_for_gives_a_problem()
    {
        await using var app = await TestApp.Start();
        var (helper, _) = await Uploading(app);
        await using var __ = helper;
        var id = await app.Create(TestApp.Input(), prepare: true);
        Assert.True(Waiting(await app.Event(id)));

        await app.Admin.Post("/api/helper/disconnect", null, HttpStatusCode.NoContent);
        var failed = await app.WaitForEvent(id, e => e["problem"] is not null);
        Assert.False(Waiting(failed));
        Assert.StartsWith("Nobody shares", (string)failed["problem"]!);
    }

    [Fact]
    public async Task Saving_without_prepare_or_deleting_ends_the_wait()
    {
        await using var app = await TestApp.Start();
        var (helper, missing) = await Uploading(app);
        await using var _ = helper;
        var saved = await app.Create(TestApp.Input("saved"), prepare: true);
        var deleted = await app.Create(TestApp.Input("deleted"), prepare: true);

        var result = await app.Admin.Send(HttpMethod.Put, $"/api/events/{saved}", TestApp.Input("saved"));
        Assert.False(Waiting(result!));
        await app.Admin.Send(HttpMethod.Delete, $"/api/events/{deleted}", expect: HttpStatusCode.NoContent);
        var other = await app.Create(TestApp.Input("other"), prepare: true);

        foreach (var version in missing) await helper.SendFiles(version);
        await app.WaitForState(other, "ready");
        Assert.Equal("draft", (string)(await app.Event(saved))["state"]!);
    }
}
