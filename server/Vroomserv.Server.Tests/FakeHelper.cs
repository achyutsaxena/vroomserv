using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Vroomserv.Shared;

namespace Vroomserv.Server.Tests;

/// <summary>Speaks the helper protocol, with <see cref="Samples.Files"/> as its "game folder".</summary>
public class FakeHelper : IAsyncDisposable
{
    private readonly HubConnection _hub;
    public HttpClient Http { get; }
    public string Token { get; }
    public int UserId { get; private set; }
    public List<ModsRequest> ModRequests { get; } = [];
    public List<string> Cancelled { get; } = [];
    public Func<ModsRequest, Task> OnMods { get; set; }
    /// <summary>Whether the race files the server asks for are sent.</summary>
    public bool Sends { get; set; } = true;

    private FakeHelper(Uri address, string token)
    {
        Token = token;
        Http = Client(address);
        Http.DefaultRequestHeaders.Add(HelperProtocol.TokenHeader, token);
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(address, HelperProtocol.HubPath), o =>
            {
                o.Headers.Add(HelperProtocol.TokenHeader, token);
                o.Headers.Add(HelperProtocol.VersionHeader, HelperProtocol.Version.ToString());
            })
            .AddJsonProtocol(j => j.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)))
            .Build();
        OnMods = r => Upload(r.TransferId, new byte[] { 1, 2, 3 });
        _hub.On<ModsRequest>(HelperProtocol.SendMods, request =>
        {
            ModRequests.Add(request);
            _ = Task.Run(() => OnMods(request));
        });
        _hub.On<string>(HelperProtocol.CancelTransfer, Cancelled.Add);
    }

    /// <summary>A client that says it speaks the current protocol.</summary>
    public static HttpClient Client(Uri address)
    {
        var http = new HttpClient { BaseAddress = address };
        http.DefaultRequestHeaders.Add(HelperProtocol.VersionHeader, HelperProtocol.Version.ToString());
        return http;
    }

    public static async Task<string> Pair(TestApp app, Browser? user = null)
    {
        var code = (string)(await (user ?? app.Admin).Post("/api/helper/pairing-code"))!["code"]!;
        using var http = Client(app.Address);
        var response = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code.ToLowerInvariant()));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PairResponse>())!.Token;
    }

    /// <param name="catalogue">Null connects without sending one.</param>
    /// <param name="user">Whose PC this is; the admin when null.</param>
    public static async Task<FakeHelper> Connect(TestApp app, CatalogueUpload? catalogue, string? token = null,
        Action<FakeHelper>? setUp = null, Browser? user = null)
    {
        var helper = new FakeHelper(app.Address, token ?? await Pair(app, user));
        helper.UserId = (int)(await (user ?? app.Admin).Get("/api/auth/me"))!["id"]!;
        setUp?.Invoke(helper);
        await helper._hub.StartAsync();
        await TestApp.Until(() => app.Service<HelperLink.HelperConnection>().IsConnected(helper.UserId));
        if (catalogue is not null) await helper.SendCatalogue(catalogue);
        return helper;
    }

    public async Task<CatalogueUploadResult> SendCatalogue(CatalogueUpload catalogue)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalogue, JsonSerializerOptions.Web);
        var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(bytes);
        var content = new ByteArrayContent(compressed.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        var response = await Http.PutAsync(HelperProtocol.CataloguePath, content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = (await response.Content.ReadFromJsonAsync<CatalogueUploadResult>())!;
        if (Sends)
            foreach (var version in result.MissingFiles ?? [])
                Assert.Equal(HttpStatusCode.NoContent, await SendFiles(version));
        return result;
    }

    public async Task<HttpStatusCode> SendFiles(string version, byte[]? zip = null)
    {
        zip ??= Zip(Samples.Files[version].Select(f => (f.Key, f.Value)).ToArray());
        using var response = await Http.PutAsync(HelperProtocol.RaceFilesPath + version, new ByteArrayContent(zip));
        return response.StatusCode;
    }

    public static byte[] Zip(params (string Path, byte[] Bytes)[] files)
    {
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in files)
            {
                using var entry = archive.CreateEntry(path).Open();
                entry.Write(bytes);
            }
        return zip.ToArray();
    }

    public async Task<HttpStatusCode> Upload(string transferId, byte[] bytes) =>
        (await Http.PostAsync(HelperProtocol.TransfersPath + transferId, new ByteArrayContent(bytes))).StatusCode;

    public Task<HttpResponseMessage> Fail(string transferId, string message) =>
        Http.PostAsJsonAsync(HelperProtocol.TransfersPath + transferId + "/error", new TransferError(message));

    public Task Disconnect() => _hub.StopAsync();

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        Http.Dispose();
    }
}
