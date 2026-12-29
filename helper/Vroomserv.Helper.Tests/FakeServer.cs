using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vroomserv.Helper.Core;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Tests;

/// <summary>The helper's half of docs/api.md, just enough to test against.</summary>
public sealed class FakeServer : IAsyncDisposable
{
    public const string Code = "ABCD1234", Token = "test-token";

    public sealed class Upload
    {
        public long Bytes;
        public bool Complete;
        public string? Error;
        public MemoryStream? Kept;
        public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class HelperHub(FakeServer server) : Hub
    {
        public override Task OnConnectedAsync()
        {
            server.ConnectionId = Context.ConnectionId;
            server.HubProtocol = Context.GetHttpContext()!.Request.Headers[HelperProtocol.VersionHeader];
            server.Connections++;
            return Task.CompletedTask;
        }
    }

    private WebApplication _app = null!;

    public string Url { get; private set; } = "";
    public string? ConnectionId { get; private set; }
    public int Connections { get; private set; }
    public bool RefuseToken { get; set; }
    /// <summary>Pause after each block of an upload, to leave time to cancel it.</summary>
    public int ReadDelayMs { get; set; }
    public bool KeepUploads { get; set; } = true;
    public CatalogueUpload? Catalogue { get; private set; }
    /// <summary>Asked for in the catalogue reply until a file is accepted.</summary>
    public string? RaceServerNeeded { get; set; }
    public string? RaceServerRefusal { get; set; }
    public byte[]? RaceServer { get; private set; }
    public int PicturesBeforeRaceServer { get; private set; }
    public ConcurrentDictionary<string, byte[]> Thumbs { get; } = new();
    public ConcurrentDictionary<string, Upload> Uploads { get; } = new();
    /// <summary>Race files by version. A version already here is not asked for again.</summary>
    public ConcurrentDictionary<string, byte[]> RaceFiles { get; } = new();
    public ConcurrentQueue<string> RaceFilePuts { get; } = new();
    public ConcurrentDictionary<string, bool> RefusedVersions { get; } = new();
    /// <summary>Method and path of every request without the protocol header's right value.</summary>
    public ConcurrentQueue<string> WithoutProtocol { get; } = new();
    public ConcurrentQueue<string> Requests { get; } = new();
    public string? HubProtocol { get; private set; }
    /// <summary>Answer 426 to everything, as a server newer than the helper does.</summary>
    public bool RefuseProtocol { get; set; }

    public static async Task<FakeServer> StartAsync(int port = 0)
    {
        var server = new FakeServer();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = null);
        builder.Services.AddSingleton(server);
        builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(ServerApi.Json.Converters[0]));
        var app = server._app = builder.Build();

        app.Use(async (context, next) =>
        {
            var request = $"{context.Request.Method} {context.Request.Path}";
            server.Requests.Enqueue(request);
            if (context.Request.Headers[HelperProtocol.VersionHeader] != "2") server.WithoutProtocol.Enqueue(request);
            if (server.RefuseProtocol)
            {
                context.Response.StatusCode = 426;
                await context.Response.WriteAsJsonAsync(new { message = "This Vroom Helper is too old. Download the new one." });
            }
            else if (context.Request.Path != HelperProtocol.PairPath &&
                (server.RefuseToken || context.Request.Headers[HelperProtocol.TokenHeader] != Token))
                context.Response.StatusCode = 401;
            else await next();
        });
        app.MapHub<HelperHub>(HelperProtocol.HubPath);
        app.MapPost(HelperProtocol.PairPath, (PairRequest request) => request.Code == Code
            ? Results.Json(new PairResponse(Token))
            : Results.Json(new { message = "That code is not right." }, statusCode: 400));
        app.MapPut(HelperProtocol.CataloguePath, async (HttpRequest request) =>
        {
            Stream body = request.Body;
            if (request.Headers.ContentEncoding == "gzip") body = new GZipStream(body, CompressionMode.Decompress);
            var catalogue = (await JsonSerializer.DeserializeAsync<CatalogueUpload>(body, ServerApi.Json))!;
            server.Catalogue = catalogue;
            var hashes = catalogue.Cars.SelectMany(c => c.Skins.Select(s => s.ThumbHash).Append(c.ThumbHash))
                .Concat(catalogue.Tracks.SelectMany(t => t.Layouts.SelectMany(l => new[] { l.PreviewHash, l.OutlineHash })))
                .OfType<string>().Distinct().Where(h => !server.Thumbs.ContainsKey(h)).ToList();
            var missing = catalogue.Cars.Select(c => c.Version).Concat(catalogue.Tracks.Select(t => t.Version))
                .Append(catalogue.GameVersion).Where(v => v != "" && !server.RaceFiles.ContainsKey(v)).Distinct().ToList();
            return Results.Json(new CatalogueUploadResult(hashes, server.RaceServerNeeded, missing));
        });
        app.MapPut(HelperProtocol.RaceServerPath, async (HttpRequest request) =>
        {
            var file = new MemoryStream();
            await request.Body.CopyToAsync(file);
            if (server.RaceServerRefusal is { } why) return Results.Json(new { message = why }, statusCode: 400);
            server.PicturesBeforeRaceServer = server.Thumbs.Count;
            server.RaceServer = file.ToArray();
            server.RaceServerNeeded = null;
            return Results.NoContent();
        });
        app.MapPut(HelperProtocol.RaceFilesPath + "{version}", async (string version, HttpRequest request) =>
        {
            var body = new MemoryStream();
            await request.Body.CopyToAsync(body);
            server.RaceFilePuts.Enqueue(version);
            // The server's own check: the version of what arrived.
            using var zip = new ZipArchive(new MemoryStream(body.ToArray()));
            var received = ContentVersion.Of(zip.Entries.Select(e =>
            {
                using var entry = e.Open();
                return (e.FullName, System.Security.Cryptography.SHA256.HashData(entry));
            }).ToList());
            if (received != version || server.RefusedVersions.ContainsKey(version))
                return Results.Json(new { message = "Those are not the files of that version." }, statusCode: 400);
            server.RaceFiles[version] = body.ToArray();
            return Results.NoContent();
        });
        app.MapPut(HelperProtocol.ThumbsPath + "{hash}", async (string hash, HttpRequest request) =>
        {
            var image = new MemoryStream();
            await request.Body.CopyToAsync(image);
            if (image.Length > 1024 * 1024) return Results.StatusCode(413);
            server.Thumbs[hash] = image.ToArray();
            return Results.NoContent();
        });
        app.MapPost(HelperProtocol.TransfersPath + "{id}", async (string id, HttpRequest request) =>
        {
            var upload = server.Uploads.GetOrAdd(id, _ => new Upload());
            if (server.KeepUploads) upload.Kept = new MemoryStream();
            var buffer = new byte[128 * 1024];
            try
            {
                int read;
                while ((read = await request.Body.ReadAsync(buffer)) > 0)
                {
                    Interlocked.Add(ref upload.Bytes, read);
                    upload.Kept?.Write(buffer, 0, read);
                    if (server.ReadDelayMs > 0) await Task.Delay(server.ReadDelayMs);
                }
                upload.Complete = true;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or Microsoft.AspNetCore.Connections.ConnectionAbortedException) { }
            finally { upload.Ended.TrySetResult(); }
            return Results.NoContent();
        });
        app.MapPost(HelperProtocol.TransfersPath + "{id}/error", (string id, TransferError error) =>
        {
            var upload = server.Uploads.GetOrAdd(id, _ => new Upload());
            upload.Error = error.Message;
            upload.Ended.TrySetResult();
            return Results.NoContent();
        });

        await app.StartAsync();
        server.Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return server;
    }

    public Task CallAsync(string method, object argument) =>
        _app.Services.GetRequiredService<IHubContext<HelperHub>>().Clients.Client(ConnectionId!).SendAsync(method, argument);

    public async Task<Upload> UploadAsync(string id)
    {
        var upload = Uploads.GetOrAdd(id, _ => new Upload());
        await upload.Ended.Task.WaitAsync(TimeSpan.FromSeconds(60));
        return upload;
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await _app.StopAsync(limit.Token);
        await _app.DisposeAsync();
    }
}
