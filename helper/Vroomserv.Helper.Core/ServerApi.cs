using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vroomserv.Shared;

namespace Vroomserv.Helper.Core;

/// <summary>The server said the token or pairing code is not valid.</summary>
public sealed class PairingRejectedException(string message) : Exception(message);

/// <summary>The helper's HTTP calls. See docs/api.md.</summary>
public sealed class ServerApi : IDisposable
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    // No overall time limit: a large mod can take an hour. Short calls set their own.
    private readonly HttpClient _http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) })
    { Timeout = Timeout.InfiniteTimeSpan };

    public static readonly string ProtocolVersion = HelperProtocol.Version.ToString(CultureInfo.InvariantCulture);

    public ServerApi(string serverUrl, string? token = null)
    {
        _http.BaseAddress = new Uri(serverUrl);
        _http.DefaultRequestHeaders.Add(HelperProtocol.VersionHeader, ProtocolVersion);
        if (token is not null) _http.DefaultRequestHeaders.Add(HelperProtocol.TokenHeader, token);
    }

    /// <summary>"myserver:8100" becomes "http://myserver:8100". Null when it is not an address.</summary>
    public static string? NormalizeUrl(string? text)
    {
        text = text?.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(text)) return null;
        if (!text.Contains("://")) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host != ""
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;
    }

    public async Task<string> PairAsync(string code, CancellationToken cancel = default)
    {
        using var limit = Limit(30, cancel);
        using var reply = await _http.PostAsJsonAsync(HelperProtocol.PairPath, new PairRequest(code), Json, limit.Token);
        if (!reply.IsSuccessStatusCode)
            throw new PairingRejectedException(await Message(reply, limit.Token) ?? "The server did not accept that code.");
        return (await reply.Content.ReadFromJsonAsync<PairResponse>(Json, limit.Token))?.Token
            ?? throw new PairingRejectedException("The server sent an empty reply.");
    }

    public async Task<CatalogueUploadResult> PutCatalogueAsync(CatalogueUpload catalogue, CancellationToken cancel)
    {
        using var body = new MemoryStream();
        using (var gzip = new GZipStream(body, CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(gzip, catalogue, Json);
        var content = new ByteArrayContent(body.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");

        using var limit = Limit(300, cancel);
        using var reply = await _http.PutAsync(HelperProtocol.CataloguePath, content, limit.Token);
        await Check(reply, limit.Token);
        return (await reply.Content.ReadFromJsonAsync<CatalogueUploadResult>(Json, limit.Token))!;
    }

    public async Task PutRaceFilesAsync(string version, ZipContent zip, CancellationToken cancel)
    {
        using var limit = Limit(300, cancel);
        using var reply = await _http.PutAsync(HelperProtocol.RaceFilesPath + Uri.EscapeDataString(version), zip, limit.Token);
        await Check(reply, limit.Token);
    }

    public async Task PutThumbAsync(ThumbSource thumb, byte[] image, CancellationToken cancel)
    {
        var content = new ByteArrayContent(image);
        content.Headers.ContentType = new MediaTypeHeaderValue(thumb.Outline ? "image/png" : "image/jpeg");
        using var limit = Limit(120, cancel);
        using var reply = await _http.PutAsync(HelperProtocol.ThumbsPath + thumb.Hash, content, limit.Token);
        await Check(reply, limit.Token);
    }

    public async Task PutRaceServerAsync(string path, CancellationToken cancel)
    {
        using var content = new StreamContent(File.OpenRead(path));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var limit = Limit(600, cancel);
        using var reply = await _http.PutAsync(HelperProtocol.RaceServerPath, content, limit.Token);
        await Check(reply, limit.Token);
    }

    public async Task PostZipAsync(string transferId, ZipContent zip, CancellationToken cancel)
    {
        using var reply = await _http.PostAsync(TransferPath(transferId), zip, cancel);
        await Check(reply, cancel);
    }

    public async Task PostErrorAsync(string transferId, string message)
    {
        using var limit = Limit(30, default);
        using var reply = await _http.PostAsJsonAsync(TransferPath(transferId) + "/error", new TransferError(message), Json, limit.Token);
    }

    private static string TransferPath(string id) => HelperProtocol.TransfersPath + Uri.EscapeDataString(id);

    private static CancellationTokenSource Limit(int seconds, CancellationToken cancel)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        source.CancelAfter(TimeSpan.FromSeconds(seconds));
        return source;
    }

    private static async Task Check(HttpResponseMessage reply, CancellationToken cancel)
    {
        if (reply.StatusCode == HttpStatusCode.Unauthorized)
            throw new PairingRejectedException("The server no longer accepts this PC.");
        if (!reply.IsSuccessStatusCode)
            throw new HttpRequestException(await Message(reply, cancel) ?? $"The server replied {(int)reply.StatusCode}.",
                null, reply.StatusCode);
    }

    private static async Task<string?> Message(HttpResponseMessage reply, CancellationToken cancel)
    {
        try
        {
            var body = await reply.Content.ReadFromJsonAsync<JsonElement>(cancel);
            return body.TryGetProperty("message", out var message) ? message.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { return null; }
    }

    public void Dispose() => _http.Dispose();
}
