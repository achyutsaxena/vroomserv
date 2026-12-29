using System.Security.Cryptography;
using System.Text;

namespace Vroomserv.Shared;

/// <summary>Everything Vroom Helper and the server say to each other. See docs/api.md.</summary>
public static class HelperProtocol
{
    public const string HubPath = "/hubs/helper";
    public const string TokenHeader = "X-Helper-Token";
    /// <summary>Sent with every helper request. The server refuses a lower number.</summary>
    public const string VersionHeader = "X-Helper-Protocol";
    public const int Version = 2;
    public const string PairPath = "/api/helper/pair";
    public const string CataloguePath = "/api/helper/catalogue";
    public const string ThumbsPath = "/api/helper/thumbs/";
    public const string RaceFilesPath = "/api/helper/race-files/";
    public const string TransfersPath = "/api/helper/transfers/";
    public const string RaceServerPath = "/api/helper/race-server";

    // Hub methods the server calls on the helper.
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
    long SizeBytes, string? ThumbHash, IReadOnlyList<SkinInfo> Skins, string Version = "");

/// <param name="Id">Empty for a track without named layouts.</param>
public record LayoutInfo(string Id, string Name, int? Pitboxes, string? Length,
    string? PreviewHash, string? OutlineHash);

public record TrackInfo(string Id, string Name, bool Original, long SizeBytes,
    IReadOnlyList<LayoutInfo> Layouts, string Version = "");

/// <param name="GameVersion">Version of the game's own system/data/surfaces.ini.</param>
public record CatalogueUpload(IReadOnlyList<CarInfo> Cars, IReadOnlyList<TrackInfo> Tracks, string GameVersion = "");

/// <summary>What the server does not have yet.</summary>
/// <param name="RaceServerNeeded">"acServer" or "acServer.exe" while the server has no race server program.</param>
/// <param name="MissingFiles">Versions whose race files are wanted.</param>
public record CatalogueUploadResult(IReadOnlyList<string> MissingThumbs, string? RaceServerNeeded = null,
    IReadOnlyList<string>? MissingFiles = null);

/// <param name="Version">The helper refuses when it has another version by now.</param>
public record ModItem(ContentKind Kind, string Id, string? Version = null);
public record ModsRequest(string TransferId, IReadOnlyList<ModItem> Items);

public record TransferError(string Message);

/// <summary>Tells whether two copies of a car or track can race together.</summary>
public static class ContentVersion
{
    /// <param name="files">Every race file: its path inside the car or track folder, and its SHA-256.</param>
    public static string Of(IEnumerable<(string Path, byte[] Sha256)> files)
    {
        var lines = files.Select(f => $"{f.Path.Replace('\\', '/').ToLowerInvariant()}|{Convert.ToHexStringLower(f.Sha256)}\n")
            .Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))));
    }
}

public static class ContentId
{
    /// <summary>True when the text is one plain folder name, safe to join to a path.</summary>
    public static bool IsSafe(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && id != "." && id != ".." &&
        id == id.Trim() && !id.EndsWith('.') &&
        id.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|', ';']) < 0 &&
        !id.Any(char.IsControl);
}
