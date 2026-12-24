using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.HelperLink;
using Vroomserv.Server.Web;

namespace Vroomserv.Server.Events;

public class EventService(IDbContextFactory<AppDb> dbs, AppOptions options, CatalogueStore catalogue,
    ActivityLog activity, Notifier notifier, HelperConnection helper, PrepareSignal prepareSignal)
{
    /// <summary>Held while an event or its files change, or while it is being started.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Which event is running; set by the race manager.</summary>
    public Func<int?> RunningId { get; set; } = () => null;

    public static EventInput Input(EventRow row) =>
        JsonSerializer.Deserialize<EventInput>(row.InputJson, JsonSerializerOptions.Web)!;

    public static string Json(EventInput input) => JsonSerializer.Serialize(input, JsonSerializerOptions.Web);

    public async Task<EventRow> FindAsync(int id)
    {
        await using var db = await dbs.CreateDbContextAsync();
        return await db.Events.Include(e => e.Owner).FirstOrDefaultAsync(e => e.Id == id)
            ?? throw ApiException.NotFound("That event does not exist.");
    }

    public async Task<List<EventSummary>> ListAsync(CurrentUser user)
    {
        await using var db = await dbs.CreateDbContextAsync();
        var rows = await db.Events.Include(e => e.Owner).OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .ToListAsync();
        return rows.Select(r => Summary(r, user)).ToList();
    }

    private static bool CanEdit(EventRow row, CurrentUser user) => user.IsAdmin || row.OwnerId == user.Id;

    public EventSummary Summary(EventRow row, CurrentUser user)
    {
        var input = Input(row);
        var data = catalogue.Data;
        var track = data.Track(input.TrackId);
        var layout = track?.Layouts.FirstOrDefault(l => l.Id == input.LayoutId);
        var bytes = (track is { Original: false } ? track.SizeBytes : 0) +
            input.Cars.Sum(c => data.Car(c.CarId) is { Original: false } car ? car.SizeBytes : 0);
        return new EventSummary(row.Id, row.Name, row.State, RunningId() == row.Id, row.Problem, row.Note,
            input.TrackId, input.LayoutId, track?.Name ?? input.TrackId,
            input.LayoutId == "" ? null : layout?.Name ?? input.LayoutId,
            CatalogueStore.ThumbUrl(layout?.PreviewHash), input.Cars.Count, row.Slots, row.Imported,
            row.Owner?.Username, CanEdit(row, user), bytes, row.WaitingForHelper);
    }

    public EventDetail Detail(EventRow row, CurrentUser user)
    {
        var s = Summary(row, user);
        var input = Input(row);
        if (!s.CanEdit)
            input = input with { Settings = input.Settings.Where(p => !SettingsSchema.IsSecret(p.Key)).ToDictionary() };
        var names = input.Cars.ToDictionary(c => c.CarId, c => catalogue.Data.Car(c.CarId)?.Name ?? c.CarId);
        return new EventDetail(s.Id, s.Name, s.State, s.Running, s.Problem, s.Note, s.TrackId, s.LayoutId,
            s.TrackName, s.LayoutName, s.PreviewUrl, s.CarCount, s.Slots, s.Imported, s.OwnerName, s.CanEdit,
            s.DownloadBytes, s.WaitingForHelper, input, names);
    }

    /// <summary>
    /// Queues an event that is not ready yet, or marks it to be prepared when Vroom Helper appears.
    /// Saving without <paramref name="prepare"/> ends such a wait.
    /// </summary>
    private void SetPreparing(EventRow row, bool prepare)
    {
        row.WaitingForHelper = false;
        if (!prepare || row.State == EventState.Ready) return;
        row.Problem = null;
        if (helper.Connected) row.State = EventState.Preparing;
        else row.WaitingForHelper = true;
    }

    /// <summary>"Get ready" pressed by hand, to try again. Never needed after saving with prepare.</summary>
    public async Task PrepareAsync(int id, CurrentUser user)
    {
        await Gate.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var row = await db.Events.FirstOrDefaultAsync(e => e.Id == id)
                ?? throw ApiException.NotFound("That event does not exist.");
            if (row.State == EventState.Preparing) return;
            if (RunningId() == id) throw ApiException.Conflict("Stop the race first.");
            // Without the helper a ready event keeps the files it has.
            if (row.State == EventState.Ready && !helper.Connected) return;
            row.State = EventState.Draft;
            SetPreparing(row, true);
            await db.SaveChangesAsync();
            await activity.AddAsync($"{user.Name} started getting {row.Name} ready.");
        }
        finally { Gate.Release(); }
        prepareSignal.Wake();
        await notifier.EventsChanged();
    }

    public async Task<EventDetail> CreateAsync(EventInput? body, bool prepare, CurrentUser user)
    {
        var input = EventValidator.Shape(body);
        var slots = input.Cars.Sum(c => c.Count);
        EventValidator.Content(input, slots, catalogue.Data, new HashSet<string>());

        await using var db = await dbs.CreateDbContextAsync();
        var row = new EventRow { Name = input.Name, OwnerId = user.Id, InputJson = Json(input), Slots = slots };
        await Gate.WaitAsync();   // the preparer must not see the event before its files exist
        try
        {
            SetPreparing(row, prepare);
            db.Events.Add(row);
            await db.SaveChangesAsync();
            WriteCfg(row, input);
        }
        finally { Gate.Release(); }
        prepareSignal.Wake();
        await activity.AddAsync($"{user.Name} created {row.Name}.");
        await notifier.EventsChanged();
        return Detail(await FindAsync(row.Id), user);
    }

    public async Task<EventDetail> UpdateAsync(int id, EventInput? body, bool prepare, CurrentUser user)
    {
        var input = EventValidator.Shape(body);
        await Gate.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var row = await Editable(db, id, user);
            var before = Input(row);

            var sameCars = SameCars(before.Cars, input.Cars);
            var sameTrack = before.TrackId == input.TrackId && before.LayoutId == input.LayoutId;
            if (!sameCars) row.BaseEntryIni = null;
            // An imported event can allow fewer drivers than its entry list has; keep that while the cars stay.
            var slots = sameCars ? row.Slots : input.Cars.Sum(c => c.Count);
            // Unchanged content is accepted even with an empty catalogue, so imported events can be edited.
            if (!sameCars || !sameTrack)
                EventValidator.Content(input, slots, catalogue.Data,
                    before.Cars.SelectMany(c => c.Skins ?? []).ToHashSet());

            // Only the content and CSP decide which race files are needed.
            var sameIds = before.Cars.Select(c => c.CarId).ToHashSet().SetEquals(input.Cars.Select(c => c.CarId));
            if (!sameTrack || !sameIds || before.Csp != input.Csp)
            {
                row.State = EventState.Draft;
                row.Problem = null;
            }
            if (!sameTrack) row.Note = null;
            row.Name = input.Name;
            row.Slots = slots;
            row.InputJson = Json(input);
            SetPreparing(row, prepare);
            await db.SaveChangesAsync();
            WriteCfg(row, input);
        }
        finally { Gate.Release(); }
        prepareSignal.Wake();
        await notifier.EventsChanged();
        return Detail(await FindAsync(id), user);
    }

    private static bool SameCars(List<CarPick> a, List<CarPick> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.CarId == p.Second.CarId && p.First.Count == p.Second.Count &&
            (p.First.Skins ?? []).SequenceEqual(p.Second.Skins ?? []));

    private async Task<EventRow> Editable(AppDb db, int id, CurrentUser user)
    {
        var row = await db.Events.FirstOrDefaultAsync(e => e.Id == id)
            ?? throw ApiException.NotFound("That event does not exist.");
        if (!CanEdit(row, user)) throw ApiException.Forbidden("Only the owner or the admin can change this event.");
        if (RunningId() == id) throw ApiException.Conflict("Stop the race first.");
        if (row.State == EventState.Preparing) throw ApiException.Conflict("The event is getting ready. Wait a moment.");
        return row;
    }

    public async Task DeleteAsync(int id, CurrentUser user)
    {
        await Gate.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var row = await Editable(db, id, user);
            db.Events.Remove(row);
            await db.SaveChangesAsync();
            if (Directory.Exists(options.EventPath(id))) Directory.Delete(options.EventPath(id), true);
            await activity.AddAsync($"{user.Name} deleted {row.Name}.");
        }
        finally { Gate.Release(); }
        await notifier.EventsChanged();
    }

    public async Task<EventDetail> DuplicateAsync(int id, CurrentUser user)
    {
        int copyId;
        await Gate.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var source = await db.Events.FirstOrDefaultAsync(e => e.Id == id)
                ?? throw ApiException.NotFound("That event does not exist.");
            var input = Input(source);
            var name = input.Name.Length > 73 ? input.Name[..73] : input.Name;
            input = input with { Name = name + " (copy)" };

            var baseIni = source.BaseServerIni;
            if (!CanEdit(source, user))
            {
                // Secrets must not become readable just by copying.
                input = input with
                {
                    Settings = input.Settings.ToDictionary(p => p.Key, p => SettingsSchema.IsSecret(p.Key) ? "" : p.Value),
                };
                if (baseIni is not null)
                {
                    var ini = IniFile.Parse(baseIni);
                    ini.Find("SERVER")?.Remove("PASSWORD");
                    ini.Find("SERVER")?.Remove("ADMIN_PASSWORD");
                    baseIni = ini.ToString();
                }
            }

            var copy = new EventRow
            {
                Name = input.Name, OwnerId = user.Id, InputJson = Json(input), Slots = source.Slots, Note = source.Note,
                BaseServerIni = baseIni, BaseEntryIni = source.BaseEntryIni,
                State = source.State == EventState.Ready ? EventState.Ready : EventState.Draft,
            };
            db.Events.Add(copy);
            await db.SaveChangesAsync();
            copyId = copy.Id;
            foreach (var part in new[] { "content", "system" })
                FileTree.Copy(Path.Combine(options.EventPath(id), part), Path.Combine(options.EventPath(copyId), part));
            WriteCfg(copy, input);
            await activity.AddAsync($"{user.Name} duplicated {source.Name}.");
        }
        finally { Gate.Release(); }
        await notifier.EventsChanged();
        return Detail(await FindAsync(copyId), user);
    }

    /// <summary>Writes cfg/ from the event.</summary>
    private void WriteCfg(EventRow row, EventInput input)
    {
        var cfg = Path.Combine(options.EventPath(row.Id), "cfg");
        Directory.CreateDirectory(cfg);
        var baseIni = row.BaseServerIni is null ? null : IniFile.Parse(row.BaseServerIni);
        EventIni.Server(input, row.Slots, baseIni, options).Save(Path.Combine(cfg, "server_cfg.ini"));
        var entries = row.BaseEntryIni is null ? EventIni.Entries(input, catalogue.Data) : IniFile.Parse(row.BaseEntryIni);
        entries.Save(Path.Combine(cfg, "entry_list.ini"));

        var welcome = Path.Combine(cfg, "welcome.txt");
        if (input.Settings.GetValueOrDefault(SettingsSchema.WelcomeMessage) is { Length: > 0 } text)
            File.WriteAllText(welcome, text);
        else if (File.Exists(welcome))
            File.Delete(welcome);
    }
}
