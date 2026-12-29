using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Events;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Downloads;

/// <summary>Pipes Vroom Helper's upload straight into the waiting browser. Nothing is written to disk.</summary>
public static class DownloadEndpoints
{
    private static readonly TimeSpan HelperWait = TimeSpan.FromSeconds(60);

    public static void MapDownloads(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/events/{id:int}/downloads", async (int id, HttpContext c, EventService events,
            CatalogueStore store, HelperConnection helper, IDbContextFactory<AppDb> dbs) =>
            await PlanAsync(await events.FindAsync(id), c, store, helper, dbs)).RequireAuthorization();

        var api = app.MapGroup("/api/downloads").RequireAuthorization();

        api.MapGet("/cars/{id}", (string id, string? version, CatalogueStore store, HttpContext c,
                HelperConnection helper, Transfers transfers) =>
            ModAsync(ContentKind.Car, id, version, store, c, helper, transfers));
        api.MapGet("/tracks/{id}", (string id, string? version, CatalogueStore store, HttpContext c,
                HelperConnection helper, Transfers transfers) =>
            ModAsync(ContentKind.Track, id, version, store, c, helper, transfers));

        api.MapGet("/events/{id:int}", async (int id, int? from, CatalogueStore store, EventService events, HttpContext c,
            HelperConnection helper, Transfers transfers, IDbContextFactory<AppDb> dbs) =>
        {
            var row = await events.FindAsync(id);
            var plan = await PlanAsync(row, c, store, helper, dbs);
            if (plan.Parts.Count == 0 && plan.Missing.Count > 0) throw Gone();
            if (plan.Parts.Count == 0 && plan.Original.Count > 0 && plan.Have.Count == 0) throw Original();
            var part = plan.Parts.FirstOrDefault(p => p.UserId == from)
                ?? throw ApiException.Conflict("What there is to download has changed. Look again.", "planChanged");
            await SendAsync(c, helper, transfers, part.UserId, row.Name,
                part.Items.Select(i => Item(i.Kind, i.Id, i.Version)).ToList());
        });
    }

    private static async Task<DownloadPlan> PlanAsync(EventRow row, HttpContext context, CatalogueStore store,
        HelperConnection helper, IDbContextFactory<AppDb> dbs)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var names = await db.Users.ToDictionaryAsync(u => u.Id, u => u.Username);
        return DownloadPlan.For(EventService.Input(row), row.OwnerId, context.SignedInUser()!.Id, store.Data,
            names, helper.IsConnected);
    }

    private static Task ModAsync(ContentKind kind, string id, string? version, CatalogueStore store,
        HttpContext context, HelperConnection helper, Transfers transfers)
    {
        var entry = store.Data.Find(kind, id, version) ?? throw Gone();
        if (entry.Original) throw Original();
        var owner = entry.Owners.FirstOrDefault(helper.IsConnected);
        if (owner == 0) throw ApiException.HelperOff();
        return SendAsync(context, helper, transfers, owner, entry.Id, [Item(kind, entry.Id, entry.Version)]);
    }

    private static ModItem Item(ContentKind kind, string id, string version) =>
        new(kind, id, version == "" ? null : version);

    private static ApiException Gone() => ApiException.NotFound("Nobody shares that version.");

    private static ApiException Original() =>
        ApiException.Forbidden("This comes with the game or its DLC. You need to own it.", "original");

    /// <summary>A file name made only of safe characters.</summary>
    public static string FileName(string name)
    {
        var safe = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_').ToArray()).Trim();
        return (safe.Length == 0 ? "download" : safe[..Math.Min(safe.Length, 100)]) + ".zip";
    }

    private static async Task SendAsync(HttpContext context, HelperConnection helper, Transfers transfers,
        int owner, string name, IReadOnlyList<ModItem> items)
    {
        if (!helper.IsConnected(owner)) throw ApiException.HelperOff();
        var response = context.Response;

        var transfer = transfers.Create(owner, async (body, cancel) =>
        {
            var rate = context.Features.Get<IHttpMinResponseDataRateFeature>();
            if (rate is not null) rate.MinDataRate = null;

            // Wait for the first bytes, so a helper that fails at once gives a clear error instead of a broken file.
            var buffer = new byte[81920];
            var read = await body.ReadAsync(buffer, cancel);
            if (read == 0) throw new InvalidDataException("Vroom Helper sent nothing.");

            response.ContentType = "application/zip";
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(FileName(name));
            response.Headers.ContentDisposition = disposition.ToString();
            await response.Body.WriteAsync(buffer.AsMemory(0, read), cancel);
            await body.CopyToAsync(response.Body, cancel);
        });
        // If the browser goes away, stop the upload too.
        using var gone = context.RequestAborted.Register(() => transfer.Cancel("The download was stopped."));
        try
        {
            await helper.SendAsync(owner, HelperProtocol.SendMods, new ModsRequest(transfer.Id, items));
            await transfer.Arrived.WaitAsync(HelperWait, context.RequestAborted);
            await transfer.Done.WaitAsync(context.RequestAborted);
        }
        catch (Exception e)
        {
            transfer.Cancel("The download was stopped.");
            await helper.CancelAsync(owner, transfer.Id);
            // The upload request may still be writing to this response; wait for it before letting go.
            await transfer.StopAsync();
            if (response.HasStarted || context.RequestAborted.IsCancellationRequested)
            {
                context.Abort();   // the browser then sees a failed download, not a short zip
                return;
            }
            response.Clear();
            throw new ApiException(502, e is TransferFailedException ? e.Message : "Vroom Helper did not send the files.");
        }
        finally { transfers.Remove(transfer); }
    }
}
