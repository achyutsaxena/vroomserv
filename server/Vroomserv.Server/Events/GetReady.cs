using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Data;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

/// <summary>Tells <see cref="GetReady"/> that there may be something to prepare.</summary>
public class PrepareSignal
{
    private readonly Channel<bool> _channel =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Wake() => _channel.Writer.TryWrite(true);

    public async Task WaitAsync(CancellationToken cancel) => await _channel.Reader.ReadAsync(cancel);
}

/// <summary>
/// Fetches race files through Vroom Helper and makes events ready, one at a time. The queue is the database:
/// events that are preparing, then events waiting for the helper.
/// </summary>
public class GetReady(IDbContextFactory<AppDb> dbs, AppOptions options, EventService events, HelperConnection helper,
    Transfers transfers, PrepareSignal signal, ActivityLog activity, Notifier notifier, ILogger<GetReady> log)
    : BackgroundService
{
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                await signal.WaitAsync(stopping);
                try
                {
                    while (await NextAsync(stopping) is var (id, input))
                        await PrepareAsync(id, input, stopping);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogError(e, "Getting events ready failed");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<(int Id, EventInput Input)?> NextAsync(CancellationToken stopping)
    {
        await events.Gate.WaitAsync(stopping);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(stopping);
            var row = await db.Events.Where(e => e.State == EventState.Preparing).OrderBy(e => e.Id)
                .FirstOrDefaultAsync(stopping);
            if (row is null && helper.ReadyForWork)
            {
                var running = events.RunningId();
                row = await db.Events.Where(e => e.WaitingForHelper && e.Id != running).OrderBy(e => e.Id)
                    .FirstOrDefaultAsync(stopping);
                if (row is null) return null;
                row.State = EventState.Preparing;
                row.WaitingForHelper = false;
                await db.SaveChangesAsync(stopping);
                await notifier.EventsChanged();
            }
            return row is null ? null : (row.Id, EventService.Input(row));
        }
        finally { events.Gate.Release(); }
    }

    private async Task PrepareAsync(int id, EventInput input, CancellationToken stopping)
    {
        var work = Path.Combine(options.TempPath, "ready-" + Guid.NewGuid().ToString("N"));
        var connection = helper.Generation;
        string? problem = null;
        var wait = false;   // the helper went away: try again when it is back
        try
        {
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "upload.zip");
            (wait, problem) = await FetchAsync(input, zip, connection, stopping);
            if (!wait && problem is null)
            {
                using (var stream = File.OpenRead(zip))
                    RaceFiles.Unpack(stream, work, input);
                await SwapInAsync(id, work);
            }
        }
        catch (InvalidDataException e)
        {
            problem = e.Message;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Get ready failed for event {Id}", id);
            problem = "The race files could not be saved.";
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, true);
        }

        await using var db = await dbs.CreateDbContextAsync(stopping);
        var row = await db.Events.FirstOrDefaultAsync(e => e.Id == id, stopping);
        if (row is null) return;
        row.State = !wait && problem is null ? EventState.Ready : EventState.Draft;
        row.Problem = problem;
        row.WaitingForHelper = wait;
        await db.SaveChangesAsync(stopping);
        if (!wait)
            await activity.AddAsync(problem is null ? $"{row.Name} is ready." : $"{row.Name} could not get ready: {problem}");
        await notifier.EventsChanged();
    }

    /// <summary>Asks the helper for the race files and saves its upload to <paramref name="zip"/>.</summary>
    private async Task<(bool Wait, string? Problem)> FetchAsync(EventInput input, string zip, int connection,
        CancellationToken stopping)
    {
        var transfer = transfers.Create(async (body, cancel) =>
        {
            await using var file = File.Create(zip);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await body.ReadAsync(buffer, cancel)) > 0)
            {
                if ((total += read) > RaceFiles.MaxBytes)
                    throw new InvalidDataException("The race files are larger than 200 MB.");
                await file.WriteAsync(buffer.AsMemory(0, read), cancel);
            }
        });
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(Timeout);
            await helper.SendAsync(HelperProtocol.BuildRaceFiles, new RaceFilesRequest(
                transfer.Id, input.TrackId, input.LayoutId, input.Cars.Select(c => c.CarId).ToList()));
            await transfer.Done.WaitAsync(timeout.Token);
            return (false, null);
        }
        catch (Exception e) when (e is TransferFailedException or ApiException or OperationCanceledException or IOException
            && !stopping.IsCancellationRequested)
        {
            // A broken upload can be noticed before the helper's reason or its disconnection, so give them a moment.
            for (var i = 0; i < 20 && transfer.Reported is null && helper.Generation == connection && helper.Connected; i++)
                await Task.Delay(100, stopping);
            if (transfer.Reported is { } reason) return (false, reason);
            if (helper.Generation != connection || !helper.Connected) return (true, null);
            return (false, e is OperationCanceledException ? "Vroom Helper did not send the race files in time." : e.Message);
        }
        finally
        {
            if (!transfer.Done.IsCompletedSuccessfully)
            {
                transfer.Cancel("Cancelled.");
                await helper.CancelAsync(transfer.Id);
                await transfer.StopAsync();   // let the upload let go of the file
            }
            transfers.Remove(transfer);
        }
    }

    /// <summary>The new content/ and system/ replace the old ones together; cfg/ and results/ stay.</summary>
    private async Task SwapInAsync(int id, string work)
    {
        await events.Gate.WaitAsync();
        try
        {
            var target = options.EventPath(id);
            var next = target + ".new";
            var old = target + ".old";
            foreach (var leftover in new[] { next, old })
                if (Directory.Exists(leftover)) Directory.Delete(leftover, true);

            FileTree.Copy(Path.Combine(target, "cfg"), Path.Combine(next, "cfg"));
            FileTree.Copy(Path.Combine(target, "results"), Path.Combine(next, "results"));
            foreach (var part in new[] { "content", "system" })
                Directory.Move(Path.Combine(work, part), Path.Combine(next, part));

            if (Directory.Exists(target)) Directory.Move(target, old);
            Directory.Move(next, target);
            if (Directory.Exists(old)) Directory.Delete(old, true);
        }
        finally { events.Gate.Release(); }
    }
}
