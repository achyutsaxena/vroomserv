using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Data;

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
/// Copies the stored race files into events and makes them ready, one at a time. The queue is the database:
/// events that are preparing, then waiting events whose files have arrived.
/// </summary>
public class GetReady(IDbContextFactory<AppDb> dbs, AppOptions options, EventService events, RaceFileStore raceFiles,
    PrepareSignal signal, ActivityLog activity, Notifier notifier, ILogger<GetReady> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        await Task.Yield();
        try
        {
            while (true)
            {
                try
                {
                    while (await NextAsync(stopping) is var (id, ownerId, input))
                        await PrepareAsync(id, ownerId, input, stopping);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log.LogError(e, "Getting events ready failed");
                }
                await signal.WaitAsync(stopping);
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task<(int Id, int? OwnerId, EventInput Input)?> NextAsync(CancellationToken stopping)
    {
        await events.Gate.WaitAsync(stopping);
        try
        {
            await using var db = await dbs.CreateDbContextAsync(stopping);
            var row = await db.Events.Where(e => e.State == EventState.Preparing).OrderBy(e => e.Id)
                .FirstOrDefaultAsync(stopping);
            if (row is null)
            {
                var running = events.RunningId();
                var waiting = await db.Events.Where(e => e.WaitingForFiles && e.Id != running).OrderBy(e => e.Id)
                    .ToListAsync(stopping);
                // One that must go on waiting is left alone, so it holds nothing up.
                row = waiting.FirstOrDefault(e => !raceFiles.Plan(EventService.Input(e), e.OwnerId).Wait);
                if (row is null) return null;
                row.State = EventState.Preparing;
                row.WaitingForFiles = false;
                await db.SaveChangesAsync(stopping);
                await notifier.EventsChanged();
            }
            return (row.Id, row.OwnerId, EventService.Input(row));
        }
        finally { events.Gate.Release(); }
    }

    private async Task PrepareAsync(int id, int? ownerId, EventInput input, CancellationToken stopping)
    {
        var work = Path.Combine(options.TempPath, "ready-" + Guid.NewGuid().ToString("N"));
        string? problem;
        var wait = false;
        EventInput? copied = null;   // with the versions of the files now in the event
        try
        {
            ReadyPlan plan;
            lock (raceFiles.Lock)
            {
                plan = raceFiles.Plan(input, ownerId);
                if (plan.Possible) RaceFileStore.Copy(plan, work, input);
            }
            (problem, wait) = (plan.Problem, plan.Wait);
            if (plan.Possible)
            {
                await SwapInAsync(id, work);
                copied = plan.Input;
            }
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
        row.WaitingForFiles = wait;
        // From now on a changed mod is noticed, which a missing version never would.
        if (copied is not null) row.InputJson = EventService.Json(copied);
        await db.SaveChangesAsync(stopping);
        if (!wait)
            await activity.AddAsync(problem is null ? $"{row.Name} is ready." : $"{row.Name} could not get ready: {problem}");
        await notifier.EventsChanged();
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
