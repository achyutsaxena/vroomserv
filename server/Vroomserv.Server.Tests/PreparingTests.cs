using System.Net;
using System.Text.Json.Nodes;

namespace Vroomserv.Server.Tests;

/// <summary>The main feature: create an event, then press Start. Everything between happens by itself.</summary>
public class PreparingTests
{
    private static bool Waiting(JsonNode e) => (bool)e["waitingForHelper"]!;

    private static async Task StartsStraightAway(TestApp app, int id)
    {
        var race = await app.Admin.Post($"/api/events/{id}/start", new { confirm = false });
        Assert.Contains((string)race!["state"]!, new[] { "starting", "running" });
    }

    [Fact]
    public async Task With_the_helper_on_a_new_event_becomes_ready_with_no_further_calls()
    {
        await using var app = await TestApp.Start();
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue());
        var id = await app.Create(TestApp.Input(), prepare: true);

        var ready = await app.WaitForState(id, "ready");
        Assert.False(Waiting(ready));
        Assert.True(File.Exists(app.EventFile(id, "content", "tracks", "csp", "harbor_loop", "data", "surfaces.ini")));
        Assert.Single(helper.RaceRequests);
        await StartsStraightAway(app, id);
    }

    [Fact]
    public async Task With_the_helper_off_the_event_waits_and_is_prepared_when_it_connects()
    {
        await using var app = await TestApp.Start();
        string token;
        await using (var first = await FakeHelper.Connect(app, Samples.Catalogue()))
            token = first.Token;
        await TestApp.Until(() => !app.Service<HelperLink.HelperConnection>().Connected);

        var one = await app.Create(TestApp.Input("one"), prepare: true);
        var two = await app.Create(TestApp.Input("two"), prepare: true);
        var draft = await app.Create(TestApp.Input("just a draft"));
        Assert.True(Waiting(await app.Event(one)));
        Assert.Equal("draft", (string)(await app.Event(one))["state"]!);
        await app.Admin.Post($"/api/events/{two}/get-ready", null, HttpStatusCode.Accepted);
        await app.Admin.Post($"/api/events/{one}/start", new { confirm = false }, HttpStatusCode.Conflict);

        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue(), token);
        await app.WaitForState(one, "ready");
        await app.WaitForState(two, "ready");
        Assert.Equal("draft", (string)(await app.Event(draft))["state"]!);
        Assert.Equal(2, helper.RaceRequests.Count);
        await StartsStraightAway(app, one);
    }

    [Fact]
    public async Task A_helper_that_drops_midway_puts_the_event_back_to_waiting()
    {
        await using var app = await TestApp.Start();
        FakeHelper? dropping = null;
        await using var first = await FakeHelper.Connect(app, Samples.Catalogue(),
            setUp: h => h.OnRaceFiles = _ => dropping!.Disconnect());
        dropping = first;
        var id = await app.Create(TestApp.Input(), prepare: true);

        var waiting = await app.WaitForEvent(id, Waiting);
        Assert.Equal("draft", (string)waiting["state"]!);
        Assert.Null(waiting["problem"]);

        await using var second = await FakeHelper.Connect(app, Samples.Catalogue(), first.Token);
        await app.WaitForState(id, "ready");
        await StartsStraightAway(app, id);
    }

    [Fact]
    public async Task A_restart_keeps_waiting_events_and_returns_preparing_ones_to_waiting()
    {
        await using var app = await TestApp.Start();
        string token;
        int preparing;
        await using (var helper = await FakeHelper.Connect(app, Samples.Catalogue(),
            setUp: h => h.OnRaceFiles = _ => Task.CompletedTask))
        {
            token = helper.Token;
            preparing = await app.Create(TestApp.Input("preparing"), prepare: true);
            await app.WaitForState(preparing, "preparing");
            await app.Restart();
        }
        var waiting = await app.Create(TestApp.Input("waiting"), prepare: true);
        await app.Restart();

        Assert.True(Waiting(await app.Event(preparing)));
        Assert.True(Waiting(await app.Event(waiting)));
        await using var back = await FakeHelper.Connect(app, Samples.Catalogue(), token);
        await app.WaitForState(preparing, "ready");
        await app.WaitForState(waiting, "ready");
        await StartsStraightAway(app, waiting);
    }

    [Fact]
    public async Task A_real_failure_is_reported_and_not_retried()
    {
        await using var app = await TestApp.Start();
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue());
        helper.OnRaceFiles = async r => await helper.Fail(r.TransferId, "harbor_loop is not installed");
        var id = await app.Create(TestApp.Input(), prepare: true);

        var failed = await app.WaitForEvent(id, e => e["problem"] is not null);
        Assert.Equal("harbor_loop is not installed", (string)failed["problem"]!);
        Assert.Equal("draft", (string)failed["state"]!);
        Assert.False(Waiting(failed));

        // A zip with a file that was not asked for, or with one missing, is refused too.
        foreach (var (zip, expected) in new (Func<Shared.RaceFilesRequest, byte[]>, string)[]
        {
            (r => FakeHelper.RaceZip(r, extra: ["content/../../evil.ini"]), "not asked for"),
            (r => FakeHelper.RaceZip(r, leaveOut: "system/data/surfaces.ini"), "did not send"),
            (_ => [1, 2, 3], ""),
        })
        {
            helper.OnRaceFiles = r => helper.Upload(r.TransferId, zip(r));
            var before = helper.RaceRequests.Count;
            await app.Admin.Post($"/api/events/{id}/get-ready", null, HttpStatusCode.Accepted);
            await TestApp.Until(() => helper.RaceRequests.Count > before);
            failed = await app.WaitForEvent(id, e => (string)e["state"]! == "draft" && e["problem"] is not null);
            Assert.Contains(expected, (string)failed["problem"]!);
        }
        Assert.False(File.Exists(Path.Combine(app.DataPath, "evil.ini")));
        Assert.Equal(4, helper.RaceRequests.Count);
    }

    [Fact]
    public async Task A_helper_that_stays_silent_times_out()
    {
        await using var app = await TestApp.Start();
        app.Service<Events.GetReady>().Timeout = TimeSpan.FromSeconds(1);
        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue());
        helper.OnRaceFiles = _ => Task.CompletedTask;
        var id = await app.Create(TestApp.Input(), prepare: true);

        var failed = await app.WaitForEvent(id, e => e["problem"] is not null);
        Assert.Contains("in time", (string)failed["problem"]!);
        await TestApp.Until(() => helper.Cancelled.Count == 1);
    }

    [Fact]
    public async Task Saving_without_prepare_or_deleting_ends_the_wait()
    {
        await using var app = await TestApp.Start();
        string token;
        await using (var first = await FakeHelper.Connect(app, Samples.Catalogue()))
            token = first.Token;
        await TestApp.Until(() => !app.Service<HelperLink.HelperConnection>().Connected);
        var saved = await app.Create(TestApp.Input("saved"), prepare: true);
        var deleted = await app.Create(TestApp.Input("deleted"), prepare: true);

        var result = await app.Admin.Send(HttpMethod.Put, $"/api/events/{saved}", TestApp.Input("saved"));
        Assert.False(Waiting(result!));
        await app.Admin.Send(HttpMethod.Delete, $"/api/events/{deleted}", expect: HttpStatusCode.NoContent);
        var other = await app.Create(TestApp.Input("other"), prepare: true);

        await using var helper = await FakeHelper.Connect(app, Samples.Catalogue(), token);
        await app.WaitForState(other, "ready");
        Assert.Single(helper.RaceRequests);
        Assert.Equal("draft", (string)(await app.Event(saved))["state"]!);
    }
}
