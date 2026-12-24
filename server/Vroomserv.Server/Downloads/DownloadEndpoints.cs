using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Net.Http.Headers;
using Vroomserv.Server.Catalogue;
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
        var api = app.MapGroup("/api/downloads").RequireAuthorization();

        api.MapGet("/cars/{id}", (string id, CatalogueStore store, HttpContext c, HelperConnection helper, Transfers transfers) =>
        {
            var car = store.Data.Car(id) ?? throw ApiException.NotFound("That car is not in the catalogue.");
            if (car.Original) throw Original();
            return SendAsync(c, helper, transfers, car.Id, [new ModItem(ContentKind.Car, car.Id)]);
        });

        api.MapGet("/tracks/{id}", (string id, CatalogueStore store, HttpContext c, HelperConnection helper, Transfers transfers) =>
        {
            var track = store.Data.Track(id) ?? throw ApiException.NotFound("That track is not in the catalogue.");
            if (track.Original) throw Original();
            return SendAsync(c, helper, transfers, track.Id, [new ModItem(ContentKind.Track, track.Id)]);
        });

        api.MapGet("/events/{id:int}", async (int id, CatalogueStore store, EventService events, HttpContext c,
            HelperConnection helper, Transfers transfers) =>
        {
            var row = await events.FindAsync(id);
            var input = EventService.Input(row);
            var data = store.Data;
            var missing = ApiException.NotFound("Some of this event's content is not in the catalogue.");

            var items = new List<ModItem>();
            var track = data.Track(input.TrackId) ?? throw missing;
            if (!track.Original) items.Add(new ModItem(ContentKind.Track, track.Id));
            foreach (var pick in input.Cars)
            {
                var car = data.Car(pick.CarId) ?? throw missing;
                if (!car.Original) items.Add(new ModItem(ContentKind.Car, car.Id));
            }
            if (items.Count == 0) throw Original();
            await SendAsync(c, helper, transfers, row.Name, items);
        });
    }

    private static ApiException Original() =>
        ApiException.Forbidden("This comes with the game or its DLC. You need to own it.", "original");

    /// <summary>A file name made only of safe characters.</summary>
    public static string FileName(string name)
    {
        var safe = new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_').ToArray()).Trim();
        return (safe.Length == 0 ? "download" : safe[..Math.Min(safe.Length, 100)]) + ".zip";
    }

    private static async Task SendAsync(HttpContext context, HelperConnection helper, Transfers transfers,
        string name, IReadOnlyList<ModItem> items)
    {
        if (!helper.Connected) throw ApiException.HelperOff();
        var response = context.Response;

        var transfer = transfers.Create(async (body, cancel) =>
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
            await helper.SendAsync(HelperProtocol.SendMods, new ModsRequest(transfer.Id, items));
            await transfer.Arrived.WaitAsync(HelperWait, context.RequestAborted);
            await transfer.Done.WaitAsync(context.RequestAborted);
        }
        catch (Exception e)
        {
            transfer.Cancel("The download was stopped.");
            await helper.CancelAsync(transfer.Id);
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
