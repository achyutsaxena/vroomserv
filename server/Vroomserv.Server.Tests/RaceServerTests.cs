using System.Net;
using System.Security.Cryptography;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Racing;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

/// <summary>Vroom Helper supplying the race server program. The "program" here is made up.</summary>
public class RaceServerTests
{
    private static readonly byte[] Program = "a made-up race server"u8.ToArray();
    private static readonly CatalogueUpload Empty = new([], []);

    private static Task<TestApp> Start(string? acServerPath = null) => TestApp.Start(realAcServer: true,
        config: new() { ["Vroomserv:AcServerPath"] = acServerPath ?? Path.Combine(Path.GetTempPath(), "nowhere", "acServer") },
        raceServer: new(Convert.ToHexStringLower(SHA256.HashData(Program))));

    private static Task<HttpResponseMessage> Send(FakeHelper helper, byte[] bytes) =>
        helper.Http.PutAsync(HelperProtocol.RaceServerPath, new ByteArrayContent(bytes));

    private static async Task<bool> Ready(TestApp app) =>
        (bool)(await app.Admin.Get("/api/helper/status"))!["raceServerReady"]!;

    [Fact]
    public async Task The_right_file_is_kept_used_and_not_asked_for_again()
    {
        await using var app = await Start();
        await using var helper = await FakeHelper.Connect(app, null);
        var options = app.Service<AppOptions>();
        Assert.Equal(AppOptions.RaceServerName, (await helper.SendCatalogue(Empty)).RaceServerNeeded);
        Assert.False(await Ready(app));
        Assert.NotNull(app.Service<IAcServer>().Unavailable);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(helper, Program)).StatusCode);

        var kept = Path.Combine(app.DataPath, "race-server", AppOptions.RaceServerName);
        Assert.Equal(Program, File.ReadAllBytes(kept));
        if (!OperatingSystem.IsWindows()) Assert.True(File.GetUnixFileMode(kept).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(kept, options.RaceServerFile);
        Assert.Null(app.Service<IAcServer>().Unavailable);
        Assert.True(await Ready(app));
        Assert.Null((await helper.SendCatalogue(Empty)).RaceServerNeeded);
        Assert.Equal(HttpStatusCode.Conflict, (await Send(helper, Program)).StatusCode);
        Assert.Empty(Directory.EnumerateFileSystemEntries(options.TempPath));
    }

    [Fact]
    public async Task Another_file_or_a_large_one_is_refused_and_nothing_is_left()
    {
        await using var app = await Start();
        await using var helper = await FakeHelper.Connect(app, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(helper, [1, 2, 3])).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send(helper, new byte[32 * 1024 * 1024 + 1])).StatusCode);

        var options = app.Service<AppOptions>();
        Assert.Null(options.RaceServerFile);
        Assert.Empty(Directory.EnumerateFileSystemEntries(options.TempPath));
    }

    [Fact]
    public async Task A_stranger_cannot_send_it()
    {
        await using var app = await Start();
        using var stranger = new HttpClient { BaseAddress = app.Address };
        using var reply = await stranger.PutAsync(HelperProtocol.RaceServerPath, new ByteArrayContent(Program));
        Assert.Equal(HttpStatusCode.Unauthorized, reply.StatusCode);
        Assert.Null(app.Service<AppOptions>().RaceServerFile);
    }

    [Fact]
    public async Task A_program_at_the_configured_path_comes_first()
    {
        var configured = Path.GetTempFileName();
        try
        {
            await using var app = await Start(configured);
            await using var helper = await FakeHelper.Connect(app, null);
            var options = app.Service<AppOptions>();
            Directory.CreateDirectory(Path.GetDirectoryName(options.UploadedRaceServerPath)!);
            File.WriteAllBytes(options.UploadedRaceServerPath, Program);
            Assert.Equal(configured, options.RaceServerFile);
            Assert.Null((await helper.SendCatalogue(Empty)).RaceServerNeeded);

            File.Delete(options.UploadedRaceServerPath);
            Assert.Equal(HttpStatusCode.Conflict, (await Send(helper, Program)).StatusCode);
        }
        finally { File.Delete(configured); }
    }
}
