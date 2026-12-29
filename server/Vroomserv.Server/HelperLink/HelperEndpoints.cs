using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Events;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.HelperLink;

/// <summary>The pairing codes that are currently valid, one per user.</summary>
public class PairingCodes
{
    private readonly Dictionary<int, (string Code, DateTime Expires)> _codes = [];

    public (string Code, DateTime ExpiresAt) Create(int userId) =>
        Set(userId, RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 8));

    /// <summary>Takes the code the server was started with, for the admin. A short one is ignored.</summary>
    public void Seed(int adminId, string? code)
    {
        if (code?.Trim() is { Length: >= 8 } given) Set(adminId, given);
    }

    private (string, DateTime) Set(int userId, string code)
    {
        var expires = DateTime.UtcNow.AddMinutes(10);
        lock (_codes) _codes[userId] = (code, expires);
        return (code, expires);
    }

    /// <summary>Whose code this is, or null. A code works once, typed with or without the gap the web page shows.</summary>
    public int? Use(string? code)
    {
        lock (_codes)
        {
            foreach (var (user, valid) in _codes)
            {
                if (DateTime.UtcNow > valid.Expires ||
                    !string.Equals(code?.Replace(" ", ""), valid.Code, StringComparison.OrdinalIgnoreCase)) continue;
                _codes.Remove(user);
                return user;
            }
            return null;
        }
    }
}

/// <summary>The one race server program accepted from the helper, because the server runs it.</summary>
public record RaceServerHash(string Sha256)
{
    /// <summary>The file that comes with Assetto Corsa, for the system the server runs on.</summary>
    public static RaceServerHash Official { get; } = new(OperatingSystem.IsWindows()
        ? "e786e4903373600a21a5f325f08fef53c234c268f78ea030b059fbfe40c4cb03"
        : "09abb6ae684fe5a0ed268213622c21ad74bb7df2e6de596349c75a9afb38bb07");
}

public static class HelperEndpoints
{
    private const int MaxRaceServerBytes = 32 * 1024 * 1024;

    public static void MapHelperLink(this IEndpointRouteBuilder app)
    {
        var mine = app.MapGroup("/api/helper").RequireAuthorization();
        mine.MapGet("/status", (HttpContext c, HelperConnection helper) => helper.StatusAsync(c.SignedInUser()!.Id));
        mine.MapGet("/people", People);
        mine.MapPost("/pairing-code", (HttpContext c, PairingCodes codes) =>
        {
            var (code, expiresAt) = codes.Create(c.SignedInUser()!.Id);
            return new { code, expiresAt };
        });
        mine.MapPost("/disconnect", async (HttpContext c, HelperConnection helper, ActivityLog activity) =>
        {
            var user = c.SignedInUser()!;
            await helper.RevokeAsync(user.Id);
            await activity.AddAsync($"{user.Username} disconnected their Vroom Helper.");
            return Results.NoContent();
        });
        mine.MapPost("/disconnect/{userId:int}", async (int userId, HttpContext c, HelperConnection helper,
            ActivityLog activity, IDbContextFactory<AppDb> dbs) =>
        {
            await using var db = await dbs.CreateDbContextAsync();
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                ?? throw ApiException.NotFound("That account does not exist.");
            await helper.RevokeAsync(userId);
            await activity.AddAsync($"{c.SignedInUser()!.Username} disconnected the Vroom Helper of {user.Username}.");
            return Results.NoContent();
        }).RequireAuthorization(Auth.AdminPolicy);
        app.MapGet("/api/race-server", (AppOptions options) => new { ready = options.RaceServerFile is not null })
            .RequireAuthorization();

        app.MapPost(HelperProtocol.PairPath, Pair);
        // The size limit also applies to the unzipped body.
        app.MapPut(HelperProtocol.CataloguePath, PutCatalogue)
            .WithMetadata(new RequestSizeLimitAttribute(CatalogueStore.MaxCatalogueBytes));
        app.MapPut(HelperProtocol.ThumbsPath + "{hash}", PutThumb);
        // Above the real limit, so that the store can say why.
        app.MapPut(HelperProtocol.RaceFilesPath + "{version}", PutRaceFiles)
            .WithMetadata(new RequestSizeLimitAttribute(2 * RaceFileStore.MaxItemBytes));
        // Above the real limit, so that PutRaceServer can say why.
        app.MapPut(HelperProtocol.RaceServerPath, PutRaceServer)
            .WithMetadata(new RequestSizeLimitAttribute(2 * MaxRaceServerBytes));
        app.MapPost(HelperProtocol.TransfersPath + "{transferId}", Upload);
        app.MapPost(HelperProtocol.TransfersPath + "{transferId}/error",
            (string transferId, TransferError error, HttpContext c, Transfers transfers) =>
            {
                // The transfer may well be over already: a failed upload is aborted first and reported after.
                var message = new string((error.Message ?? "").Where(c => !char.IsControl(c)).Take(300).ToArray());
                if (transfers.Find(transferId) is { } transfer)
                {
                    if (transfer.UserId != c.HelperUser()) throw ApiException.NotFound("That transfer is over.");
                    transfer.Report(message.Length > 0 ? message : "Vroom Helper could not send the files.");
                }
                return Results.NoContent();
            });
    }

    private static async Task<IResult> People(IDbContextFactory<AppDb> dbs, CatalogueStore catalogue,
        HelperConnection helper)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var libraries = catalogue.Data.Libraries;
        var users = await db.Users.OrderBy(u => u.Username).ToListAsync();
        return Results.Ok(users.Where(u => libraries.ContainsKey(u.Id)).Select(u => new
        {
            userId = u.Id, username = u.Username, connected = helper.IsConnected(u.Id),
            carCount = libraries[u.Id].Cars.Count, trackCount = libraries[u.Id].Tracks.Count,
        }));
    }

    private static async Task<PairResponse> Pair(PairRequest request, HttpContext context, PairingCodes codes,
        LoginThrottle throttle, IDbContextFactory<AppDb> dbs, ActivityLog activity, HelperConnection helper)
    {
        var key = "pair:" + context.Connection.RemoteIpAddress;
        throttle.Check(key, 5);
        await using var db = await dbs.CreateDbContextAsync();
        var user = codes.Use(request.Code) is { } id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id) : null;
        if (user is null)
        {
            throttle.Fail(key);
            throw new ApiException(401, "That pairing code is wrong or has expired.");
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        // An earlier pairing of this user stops working. The library stays until the new PC sends its own.
        await db.HelperPairings.Where(p => p.UserId == user.Id).ExecuteDeleteAsync();
        db.HelperPairings.Add(new HelperPairing { UserId = user.Id, TokenHash = HelperConnection.Hash(token) });
        await db.SaveChangesAsync();
        helper.Drop(user.Id);
        await activity.AddAsync($"{user.Username} paired Vroom Helper.");
        await helper.NotifyAsync();
        return new PairResponse(token);
    }

    private static async Task<CatalogueUploadResult> PutCatalogue(CatalogueUpload upload, HttpContext context,
        CatalogueStore store, RaceFileStore raceFiles, HelperConnection helper, AppOptions options)
    {
        var user = context.HelperUser();
        var missing = store.Replace(user, upload);
        // Disconnected or removed while this was arriving: the library must not come back.
        if (await helper.UserOfAsync(context.Request.Headers[HelperProtocol.TokenHeader]) is null)
        {
            store.Remove(user);
            throw new ApiException(401, "Vroom Helper is not paired.");
        }
        await helper.LibrariesChangedAsync();
        return new CatalogueUploadResult(missing,
            options.RaceServerFile is null ? AppOptions.RaceServerName : null,
            store.Data.Libraries.TryGetValue(user, out var library) ? raceFiles.Missing(library) : []);
    }

    private static async Task<IResult> PutRaceFiles(string version, HttpContext context, RaceFileStore raceFiles,
        PrepareSignal prepare, HelperConnection helper, CatalogueStore store)
    {
        var user = context.HelperUser();
        await raceFiles.ReceiveAsync(user, version, context.Request.Body, context.RequestAborted);
        prepare.Wake();
        await helper.FileArrivedAsync(!store.Data.Libraries.TryGetValue(user, out var library) ||
            raceFiles.Missing(library).Count == 0);
        return Results.NoContent();
    }

    private static async Task<IResult> PutThumb(string hash, HttpContext context, AppOptions options)
    {
        if (!CatalogueStore.IsHash(hash)) throw ApiException.BadRequest("That is not a picture name.");
        var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
        {
            if (buffer.Length + read > CatalogueStore.MaxThumbBytes)
                throw new ApiException(413, "Pictures can be 1 MB at most.");
            buffer.Write(chunk, 0, read);
        }
        var bytes = buffer.ToArray();
        if (CatalogueStore.ImageType(bytes) is null) throw ApiException.BadRequest("Only JPEG and PNG pictures.");

        var temp = Path.Combine(options.TempPath, Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(temp, bytes);
        File.Move(temp, Path.Combine(options.ThumbsPath, hash), true);
        return Results.NoContent();
    }

    private static async Task<IResult> PutRaceServer(HttpContext context, AppOptions options,
        RaceServerHash accepted, HelperConnection helper)
    {
        if (options.RaceServerFile is not null)
            throw ApiException.Conflict("The server already has the race server program.");

        var temp = Path.Combine(options.TempPath, Guid.NewGuid().ToString("N"));
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = File.Create(temp))
            {
                var chunk = new byte[65536];
                int read;
                while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
                {
                    if (file.Length + read > MaxRaceServerBytes)
                        throw new ApiException(413, "That file is too large to be the race server program.");
                    hash.AppendData(chunk, 0, read);
                    await file.WriteAsync(chunk.AsMemory(0, read), context.RequestAborted);
                }
            }
            if (Convert.ToHexStringLower(hash.GetHashAndReset()) != accepted.Sha256)
                throw ApiException.BadRequest("That is not the race server program that comes with Assetto Corsa.");

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            Directory.CreateDirectory(Path.GetDirectoryName(options.UploadedRaceServerPath)!);
            File.Move(temp, options.UploadedRaceServerPath, true);
        }
        finally
        {
            File.Delete(temp);
        }
        await helper.NotifyAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> Upload(string transferId, HttpContext context, Transfers transfers)
    {
        var transfer = transfers.Find(transferId);
        if (transfer is null || transfer.UserId != context.HelperUser())
            throw ApiException.NotFound("That transfer is over.");

        // Mods are several GB and a slow browser holds the upload back, so no size or speed limits here.
        var size = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false }) size.MaxRequestBodySize = null;
        var rate = context.Features.Get<IHttpMinRequestBodyDataRateFeature>();
        if (rate is not null) rate.MinDataRate = null;

        try
        {
            if (!await transfer.ReceiveAsync(context.Request.Body, context.RequestAborted))
                throw ApiException.Conflict("That transfer is over.");
        }
        catch (InvalidDataException e)
        {
            throw ApiException.BadRequest(e.Message);
        }
        catch (Exception e) when (e is not ApiException)
        {
            context.Abort();   // the other side gave up, so stop the helper sending
            return Results.Empty;
        }
        return Results.NoContent();
    }
}
