namespace Vroomserv.Shared;

/// <summary>Everything Vroom Helper and the server say to each other. See docs/api.md.</summary>
public static class HelperProtocol
{
    public const string HubPath = "/hubs/helper";
    public const string TokenHeader = "X-Helper-Token";
    public const string PairPath = "/api/helper/pair";
    public const string CataloguePath = "/api/helper/catalogue";
    public const string ThumbsPath = "/api/helper/thumbs/";
    public const string TransfersPath = "/api/helper/transfers/";
    public const string RaceServerPath = "/api/helper/race-server";

    // Hub methods the server calls on the helper.
    public const string BuildRaceFiles = "BuildRaceFiles";
    public const string SendMods = "SendMods";
    public const string CancelTransfer = "CancelTransfer";
}

public enum ContentKind { Car, Track }

public record PairRequest(string Code);
public record PairResponse(string Token);

public record SkinInfo(string Id, string Name, string? ThumbHash);

/// <param name="Original">Sold with the game or its DLC, so never offered for download.</param>
/// <param name="Problem">Why the car cannot be used in an event, or null when it can.</param>
public record CarInfo(string Id, string Name, string? Brand, bool Original, string? Problem,
    long SizeBytes, string? ThumbHash, IReadOnlyList<SkinInfo> Skins);

/// <param name="Id">Empty for a track without named layouts.</param>
public record LayoutInfo(string Id, string Name, int? Pitboxes, string? Length,
    string? PreviewHash, string? OutlineHash);

public record TrackInfo(string Id, string Name, bool Original, long SizeBytes,
    IReadOnlyList<LayoutInfo> Layouts);

public record CatalogueUpload(IReadOnlyList<CarInfo> Cars, IReadOnlyList<TrackInfo> Tracks);

/// <summary>Thumbnails the server does not have yet.</summary>
/// <param name="RaceServerNeeded">"acServer" or "acServer.exe" while the server has no race server program.</param>
public record CatalogueUploadResult(IReadOnlyList<string> MissingThumbs, string? RaceServerNeeded = null);

public record RaceFilesRequest(string TransferId, string TrackId, string LayoutId, IReadOnlyList<string> CarIds);

public record ModItem(ContentKind Kind, string Id);
public record ModsRequest(string TransferId, IReadOnlyList<ModItem> Items);

public record TransferError(string Message);

public static class ContentId
{
    /// <summary>True when the text is one plain folder name, safe to join to a path.</summary>
    public static bool IsSafe(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && id != "." && id != ".." &&
        id == id.Trim() && !id.EndsWith('.') &&
        id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', ';']) < 0 &&
        !id.Any(char.IsControl);
}
