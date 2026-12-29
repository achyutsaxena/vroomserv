using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

public class DownloadAndHelperTests
{
    private static async Task<(TestApp, FakeHelper)> Start()
    {
        var app = await TestApp.Start();
        return (app, await FakeHelper.Connect(app, Samples.Catalogue()));
    }

    private static async Task<HttpResponseMessage> Download(TestApp app, string url, CancellationToken cancel = default) =>
        await app.Admin.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);

    /// <summary>Sends the given blocks, then fails when asked to, with no Content-Length.</summary>
    private class Chunks(int count, bool failAtEnd) : HttpContent
    {
        public static readonly byte[] Block = RandomNumberGenerator.GetBytes(1 << 20);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var i = 0; i < count; i++) await stream.WriteAsync(Block);
            await stream.FlushAsync();
            if (failAtEnd)
            {
                await Task.Delay(300);
                throw new IOException("The disk could not be read.");
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    [Fact]
    public async Task A_large_download_streams_through_without_touching_the_disk()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        // Larger than the usual 30 MB request limit.
        const int blocks = 48;
        helper.OnMods = r => helper.Http.PostAsync(HelperProtocol.TransfersPath + r.TransferId, new Chunks(blocks, false));

        using var response = await Download(app, "/api/downloads/cars/car_a");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("car_a.zip", response.Content.Headers.ContentDisposition!.FileName!.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(blocks * Chunks.Block.Length, bytes.Length);
        Assert.True(bytes.AsSpan(bytes.Length - Chunks.Block.Length).SequenceEqual(Chunks.Block));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(app.DataPath, "tmp")));
        var item = Assert.Single(helper.ModRequests[0].Items);
        Assert.Equal((ContentKind.Car, "car_a"), (item.Kind, item.Id));
    }

    [Fact]
    public async Task A_helper_that_fails_midway_gives_a_failed_download_not_a_short_one()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        helper.OnMods = async r =>
        {
            try { await helper.Http.PostAsync(HelperProtocol.TransfersPath + r.TransferId, new Chunks(4, true)); }
            catch (HttpRequestException) { }
            // Reporting afterwards is fine even though the transfer is over.
            var reported = await helper.Fail(r.TransferId, "The disk could not be read.");
            Assert.Equal(HttpStatusCode.NoContent, reported.StatusCode);
        };

        using var response = await Download(app, "/api/downloads/cars/car_a");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Assert.ThrowsAnyAsync<Exception>(() => response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task A_helper_that_cannot_send_at_all_gives_a_clear_error()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        helper.OnMods = async r => await helper.Fail(r.TransferId, "That car is gone.");
        var error = await app.Admin.Get("/api/downloads/cars/car_a", HttpStatusCode.BadGateway);
        Assert.Equal("That car is gone.", (string)error!["message"]!);
    }

    [Fact]
    public async Task A_browser_that_gives_up_stops_the_upload()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        var uploadEnded = new TaskCompletionSource();
        helper.OnMods = async r =>
        {
            try { await helper.Http.PostAsync(HelperProtocol.TransfersPath + r.TransferId, new Chunks(2000, false)); }
            catch (HttpRequestException) { }
            uploadEnded.TrySetResult();
        };

        var response = await Download(app, "/api/downloads/tracks/harbor_loop");
        var stream = await response.Content.ReadAsStreamAsync();
        await stream.ReadExactlyAsync(new byte[1024]);
        response.Dispose();

        await uploadEnded.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await TestApp.Until(() => helper.Cancelled.Count == 1);
    }

    [Fact]
    public async Task Original_content_is_never_sent_and_a_missing_helper_is_said()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        foreach (var url in new[] { "/api/downloads/cars/car_original", "/api/downloads/tracks/track_original" })
            Assert.Equal("original", (string)(await app.Admin.Get(url, HttpStatusCode.Forbidden))!["code"]!);

        var allOriginal = TestApp.Input("Originals", "track_original", "", ("car_original", 2));
        var id = await app.Create(allOriginal);
        await app.Admin.Get($"/api/downloads/events/{id}", HttpStatusCode.Forbidden);
        Assert.Empty(helper.ModRequests);

        var mixed = await app.Create(TestApp.Input("Mixed", cars: [("car_a", 1), ("car_original", 1)]));
        using var sam = await app.AddDriver("sam");   // has no library, so is offered everything
        using (var response = await sam.Http.GetAsync($"/api/downloads/events/{mixed}?from={helper.UserId}"))
            await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(["harbor_loop", "car_a"], helper.ModRequests[0].Items.Select(i => i.Id));

        await helper.Disconnect();
        await TestApp.Until(() => !app.Service<HelperLink.HelperConnection>().IsConnected(helper.UserId));
        var off = await app.Admin.Get("/api/downloads/cars/car_a", HttpStatusCode.ServiceUnavailable);
        Assert.Equal("helperOff", (string)off!["code"]!);
    }

    [Fact]
    public async Task Pictures_are_checked_kept_and_removed_with_the_catalogue()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        var (hash, other) = (new string('a', 40), new string('b', 40));
        var car = Samples.Car("car_a") with { ThumbHash = hash };
        var result = await helper.SendCatalogue(new CatalogueUpload(
            [car, Samples.Car("../bad"), car with { Id = "car_c", ThumbHash = "../../x" }], []));
        Assert.Equal([hash], result.MissingThumbs);
        Assert.Equal(2, (await app.Admin.Get("/api/catalogue"))!["cars"]!.AsArray().Count);

        async Task<HttpStatusCode> Put(string name, byte[] bytes) =>
            (await helper.Http.PutAsync(HelperProtocol.ThumbsPath + name, new ByteArrayContent(bytes))).StatusCode;
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1];
        Assert.Equal(HttpStatusCode.BadRequest, await Put(hash, [1, 2, 3, 4]));
        Assert.Equal(HttpStatusCode.BadRequest, await Put("nothex", png));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Put(hash, [.. png, .. new byte[1 << 20]]));
        Assert.Equal(HttpStatusCode.NoContent, await Put(hash, png));

        using var picture = await app.Admin.Http.GetAsync("/api/thumbs/" + hash);
        Assert.Equal("image/png", picture.Content.Headers.ContentType!.MediaType);
        await app.Admin.Get("/api/thumbs/" + other, HttpStatusCode.NotFound);

        await helper.SendCatalogue(new CatalogueUpload([], []));
        await app.Admin.Get("/api/thumbs/" + hash, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Missing_pictures_are_asked_for_most_important_first_and_each_once()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        string Hash(char c) => new(c, 40);
        var car = Samples.Car("car_a") with { ThumbHash = Hash('1'), Skins = [new("red", "red", Hash('5')), new("blue", "blue", Hash('1'))] };
        var second = Samples.Car("car_b") with { ThumbHash = Hash('2') };
        TrackInfo Track(string id, char preview, char outline) =>
            new(id, id, false, 1, [new LayoutInfo("", id, null, null, Hash(preview), Hash(outline))]);

        var result = await helper.SendCatalogue(new CatalogueUpload([car, second], [Track("one", '3', '4'), Track("two", 'a', 'b')]));

        Assert.Equal(new[] { '1', '2', '3', 'a', '4', 'b', '5' }.Select(Hash), result.MissingThumbs);
    }

    [Fact]
    public async Task A_missing_picture_is_not_cached()
    {
        await using var app = await TestApp.Start();
        using var response = await app.Admin.Http.GetAsync("/api/thumbs/" + new string('c', 40));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Helper_routes_need_the_token_and_disconnecting_revokes_it()
    {
        var (app, helper) = await Start();
        await using var _ = app;
        await using var __ = helper;
        using var stranger = FakeHelper.Client(app.Address);
        stranger.DefaultRequestHeaders.Add(HelperProtocol.TokenHeader, "wrong");
        foreach (var url in new[] { HelperProtocol.ThumbsPath + "x", HelperProtocol.TransfersPath + "x",
            HelperProtocol.HubPath + "/negotiate?negotiateVersion=1", HelperProtocol.RaceServerPath,
            HelperProtocol.RaceFilesPath + "x" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.PostAsync(url, null)).StatusCode);

        var status = await app.Admin.Get("/api/helper/status");
        Assert.True((bool)status!["connected"]!);
        Assert.True((bool)status["paired"]!);

        await app.Admin.Post("/api/helper/disconnect", null, HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await helper.Http.PutAsync(HelperProtocol.ThumbsPath + new string('a', 40), null)).StatusCode);
        Assert.False((bool)(await app.Admin.Get("/api/helper/status"))!["paired"]!);
    }
}
