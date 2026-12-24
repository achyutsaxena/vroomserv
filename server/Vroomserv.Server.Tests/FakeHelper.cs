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

/// <summary>Speaks the helper protocol, with the sample files as its "game folder".</summary>
public class FakeHelper : IAsyncDisposable
{
    private readonly HubConnection _hub;
    public HttpClient Http { get; }
    public string Token { get; }
    public List<RaceFilesRequest> RaceRequests { get; } = [];
    public List<ModsRequest> ModRequests { get; } = [];
    public List<string> Cancelled { get; } = [];
    public Func<RaceFilesRequest, Task> OnRaceFiles { get; set; }
    public Func<ModsRequest, Task> OnMods { get; set; }
    /// <summary>The sample set whose files are its "game folder".</summary>
    public string Set { get; set; }

    private FakeHelper(Uri address, string token)
    {
        Token = token;
        Set = "made-up";
        Http = new HttpClient { BaseAddress = address };
        Http.DefaultRequestHeaders.Add(HelperProtocol.TokenHeader, token);
        _hub = new HubConnectionBuilder()
            .WithUrl(new Uri(address, HelperProtocol.HubPath), o => o.Headers.Add(HelperProtocol.TokenHeader, token))
            .AddJsonProtocol(j => j.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)))
            .Build();
        OnRaceFiles = r => Upload(r.TransferId, RaceZip(r, set: Set));
        OnMods = r => Upload(r.TransferId, new byte[] { 1, 2, 3 });
        _hub.On<RaceFilesRequest>(HelperProtocol.BuildRaceFiles, request =>
        {
            RaceRequests.Add(request);
            _ = Task.Run(() => OnRaceFiles(request));
        });
        _hub.On<ModsRequest>(HelperProtocol.SendMods, request =>
        {
            ModRequests.Add(request);
            _ = Task.Run(() => OnMods(request));
        });
        _hub.On<string>(HelperProtocol.CancelTransfer, Cancelled.Add);
    }

    public static async Task<string> Pair(TestApp app)
    {
        var code = (string)(await app.Admin.Post("/api/helper/pairing-code"))!["code"]!;
        using var http = new HttpClient { BaseAddress = app.Address };
        var response = await http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code.ToLowerInvariant()));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PairResponse>())!.Token;
    }

    /// <param name="catalogue">Null connects without sending one.</param>
    public static async Task<FakeHelper> Connect(TestApp app, CatalogueUpload? catalogue, string? token = null,
        Action<FakeHelper>? setUp = null)
    {
        var helper = new FakeHelper(app.Address, token ?? await Pair(app));
        setUp?.Invoke(helper);
        await helper._hub.StartAsync();
        await TestApp.Until(() => app.Service<HelperLink.HelperConnection>().Connected);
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
        return (await response.Content.ReadFromJsonAsync<CatalogueUploadResult>())!;
    }

    public async Task<HttpStatusCode> Upload(string transferId, byte[] bytes) =>
        (await Http.PostAsync(HelperProtocol.TransfersPath + transferId, new ByteArrayContent(bytes))).StatusCode;

    public Task<HttpResponseMessage> Fail(string transferId, string message) =>
        Http.PostAsJsonAsync(HelperProtocol.TransfersPath + transferId + "/error", new TransferError(message));

    public Task Disconnect() => _hub.StopAsync();

    /// <summary>The race files of a request, taken from the sample files.</summary>
    public static byte[] RaceZip(RaceFilesRequest request, string? leaveOut = null, string[]? extra = null,
        string set = "made-up")
    {
        var source = Path.Combine(Samples.Folder(set), "source");
        var track = $"content/tracks/{request.TrackId}/";
        var data = track + (request.LayoutId == "" ? "" : request.LayoutId + "/") + "data/";
        var wanted = new[]
        {
            track + (request.LayoutId == "" ? "models.ini" : $"models_{request.LayoutId}.ini"),
            data + "surfaces.ini", data + "drs_zones.ini", "system/data/surfaces.ini",
        };

        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] bytes)
            {
                if (name == leaveOut) return;
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
            foreach (var name in wanted)
                if (File.Exists(Path.Combine(source, name)))
                    Add(name, File.ReadAllBytes(Path.Combine(source, name)));
            foreach (var car in request.CarIds) Add($"content/cars/{car}/data.acd", [1, 2, 3]);
            foreach (var name in extra ?? []) Add(name, [6]);
        }
        return zip.ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        Http.Dispose();
    }
}
