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

/// <summary>The one pairing code that is currently valid.</summary>
public class PairingCodes
{
    private readonly object _lock = new();
    private string? _code;
    private DateTime _expires;

    public (string Code, DateTime ExpiresAt) Create()
    {
        lock (_lock)
        {
            _code = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789", 8);
            _expires = DateTime.UtcNow.AddMinutes(10);
            return (_code, _expires);
        }
    }

    /// <summary>Takes the code the server was started with. A short one is ignored.</summary>
    public void Seed(string? code)
    {
        if (code?.Trim() is not { Length: >= 8 } given) return;
        lock (_lock)
        {
            _code = given;
            _expires = DateTime.UtcNow.AddMinutes(10);
        }
    }

    /// <summary>A code works once.</summary>
    public bool Use(string? code)
    {
        lock (_lock)
        {
            if (_code is null || DateTime.UtcNow > _expires ||
                !string.Equals(code?.Trim(), _code, StringComparison.OrdinalIgnoreCase)) return false;
            _code = null;
            return true;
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
        app.MapGet("/api/helper/status", (HelperConnection helper) => helper.StatusAsync()).RequireAuthorization();

        var admin = app.MapGroup("/api/helper").RequireAuthorization(Auth.AdminPolicy);
        admin.MapPost("/pairing-code", (PairingCodes codes) =>
        {
            var (code, expiresAt) = codes.Create();
            return new { code, expiresAt };
        });
        admin.MapPost("/disconnect", async (HttpContext c, HelperConnection helper, ActivityLog activity) =>
        {
            await helper.RevokeAsync();
            await activity.AddAsync($"{c.SignedInUser()!.Username} disconnected Vroom Helper.");
            return Results.NoContent();
        });

        app.MapPost(HelperProtocol.PairPath, Pair);
        // The size limit also applies to the unzipped body.
        app.MapPut(HelperProtocol.CataloguePath, PutCatalogue)
            .WithMetadata(new RequestSizeLimitAttribute(CatalogueStore.MaxCatalogueBytes));
        app.MapPut(HelperProtocol.ThumbsPath + "{hash}", PutThumb);
        // Above the real limit, so that PutRaceServer can say why.
        app.MapPut(HelperProtocol.RaceServerPath, PutRaceServer)
            .WithMetadata(new RequestSizeLimitAttribute(2 * MaxRaceServerBytes));
        app.MapPost(HelperProtocol.TransfersPath + "{transferId}", Upload);
        app.MapPost(HelperProtocol.TransfersPath + "{transferId}/error",
            (string transferId, TransferError error, Transfers transfers) =>
            {
                // The transfer may well be over already: a failed upload is aborted first and reported after.
                var message = new string((error.Message ?? "").Where(c => !char.IsControl(c)).Take(300).ToArray());
                transfers.Find(transferId)?.Report(message.Length > 0 ? message : "Vroom Helper could not send the files.");
                return Results.NoContent();
            });
    }

    private static async Task<PairResponse> Pair(PairRequest request, HttpContext context, PairingCodes codes,
        LoginThrottle throttle, IDbContextFactory<AppDb> dbs, ActivityLog activity, HelperConnection helper)
    {
        var key = "pair:" + context.Connection.RemoteIpAddress;
        throttle.Check(key, 5);
        if (!codes.Use(request.Code))
        {
            throttle.Fail(key);
            throw new ApiException(401, "That pairing code is wrong or has expired.");
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await helper.RevokeAsync();   // an earlier pairing stops working
        await using (var db = await dbs.CreateDbContextAsync())
        {
            db.HelperPairings.Add(new HelperPairing { TokenHash = HelperConnection.Hash(token) });
            await db.SaveChangesAsync();
        }
        await activity.AddAsync("Vroom Helper was paired.");
        await helper.NotifyAsync();
        return new PairResponse(token);
    }

    private static async Task<CatalogueUploadResult> PutCatalogue(CatalogueUpload upload, CatalogueStore store,
        Notifier notifier, HelperConnection helper, PrepareSignal prepare, AppOptions options)
    {
        var missing = store.Replace(upload);
        helper.CatalogueReceived();
        prepare.Wake();   // events waiting for the helper can be prepared now
        await notifier.CatalogueChanged();
        await notifier.EventsChanged();
        await helper.NotifyAsync();
        return new CatalogueUploadResult(missing,
            options.RaceServerFile is null ? AppOptions.RaceServerName : null);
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
        var transfer = transfers.Find(transferId) ?? throw ApiException.NotFound("That transfer is over.");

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
