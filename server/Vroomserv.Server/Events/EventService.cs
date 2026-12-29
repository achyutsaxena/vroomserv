using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

public class EventService(IDbContextFactory<AppDb> dbs, AppOptions options, CatalogueStore catalogue,
    ActivityLog activity, Notifier notifier, RaceFileStore raceFiles, PrepareSignal prepareSignal)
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
        var track = Shown(data, ContentKind.Track, input.TrackId, input.TrackVersion, row.OwnerId);
        var layout = track?.Track!.Layouts.FirstOrDefault(l => l.Id == input.LayoutId);
        var bytes = input.Items().Sum(i =>
            Shown(data, i.Kind, i.Id, i.Version, row.OwnerId) is { Original: false } e ? e.SizeBytes : 0);
        var mine = data.Libraries.GetValueOrDefault(user.Id);
        var outdated = new List<Outdated>();
        var different = new List<Different>();
        foreach (var (kind, id, version) in input.Items())
        {
            if (version is null) continue;
            if (data.Find(kind, id, version) is not { } entry)
            {
                var by = data.ChangedBy(kind, id, version);
                var next = data.Find(kind, id, null, by ?? row.OwnerId);
                outdated.Add(new(kind, id, next?.Name ?? id, by, next is not null));
            }
            else if (!entry.Original && mine?.Version(kind, id) is { Length: > 0 } own && own != version)
                different.Add(new(kind, id, entry.Name, version));
        }
        return new EventSummary(row.Id, row.Name, row.State, RunningId() == row.Id, row.Problem, row.Note,
            input.TrackId, input.LayoutId, track?.Name ?? input.TrackId,
            input.LayoutId == "" ? null : layout?.Name ?? input.LayoutId,
            CatalogueStore.ThumbUrl(layout?.PreviewHash), input.Cars.Count, row.Slots, row.Imported,
            row.Owner?.Username, CanEdit(row, user), bytes, row.WaitingForFiles, outdated, different);
    }

    /// <summary>The entry to show for an item: its version, or the default once nobody has that any more.</summary>
    private static Entry? Shown(CatalogueData data, ContentKind kind, string id, string? version, int? ownerId) =>
        data.Find(kind, id, version, ownerId) ?? data.Find(kind, id, null, ownerId);

    public EventDetail Detail(EventRow row, CurrentUser user)
    {
        var s = Summary(row, user);
        var input = Input(row);
        if (!s.CanEdit)
            input = input with { Settings = input.Settings.Where(p => !SettingsSchema.IsSecret(p.Key)).ToDictionary() };
        var names = input.Cars.ToDictionary(c => c.CarId,
            c => Shown(catalogue.Data, ContentKind.Car, c.CarId, c.Version, row.OwnerId)?.Name ?? c.CarId);
        return new EventDetail(s.Id, s.Name, s.State, s.Running, s.Problem, s.Note, s.TrackId, s.LayoutId,
            s.TrackName, s.LayoutName, s.PreviewUrl, s.CarCount, s.Slots, s.Imported, s.OwnerName, s.CanEdit,
            s.DownloadBytes, s.WaitingForFiles, s.Outdated, s.Different, input, names);
    }

    /// <summary>
    /// Queues an event that is not ready yet, or marks it to be prepared when its first upload has arrived.
    /// Saving without <paramref name="prepare"/> ends such a wait.
    /// </summary>
    private void SetPreparing(EventRow row, bool prepare)
    {
        row.WaitingForFiles = false;
        if (!prepare || row.State == EventState.Ready) return;
        row.Problem = null;
        row.WaitingForFiles = raceFiles.Plan(Input(row), row.OwnerId).Wait;
        row.State = row.WaitingForFiles ? EventState.Draft : EventState.Preparing;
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
            // A ready event keeps its files when they cannot be copied again.
            if (row.State == EventState.Ready && !raceFiles.Plan(Input(row), row.OwnerId).Possible) return;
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
        var input = WithVersions(EventValidator.Shape(body), user.Id);
        var slots = input.Cars.Sum(c => c.Count);
        EventValidator.Content(input, slots, catalogue.Data, user.Id, new HashSet<string>(), []);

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
            input = KeepVersions(input, before);

            var sameCars = SameCars(before.Cars, input.Cars);
            var sameTrack = before.TrackId == input.TrackId && before.LayoutId == input.LayoutId &&
                before.TrackVersion == input.TrackVersion;
            var sameIds = before.Cars.Select(c => (c.CarId, c.Version)).ToHashSet()
                .SetEquals(input.Cars.Select(c => (c.CarId, c.Version)));
            if (!sameCars) row.BaseEntryIni = null;
            // An imported event can allow fewer drivers than its entry list has; keep that while the cars stay.
            var slots = sameCars ? row.Slots : input.Cars.Sum(c => c.Count);
            // Unchanged content is accepted even with an empty catalogue, so imported events can be edited.
            if (!sameCars || !sameTrack || !sameIds)
            {
                input = WithVersions(input, row.OwnerId);
                EventValidator.Content(input, slots, catalogue.Data, row.OwnerId,
                    before.Cars.SelectMany(c => c.Skins ?? []).ToHashSet(), before.Items().ToHashSet());
            }

            // Only the content and CSP decide which race files are needed.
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

    /// <summary>A browser that sends no version keeps the one the event has.</summary>
    private static EventInput KeepVersions(EventInput input, EventInput before) => input with
    {
        TrackVersion = input.TrackVersion ?? (input.TrackId == before.TrackId ? before.TrackVersion : null),
        Cars = input.Cars.Select(c => c with
        {
            Version = c.Version ?? before.Cars.FirstOrDefault(b => b.CarId == c.CarId)?.Version,
        }).ToList(),
    };

    /// <summary>Fills in missing versions from the default entry. It stays null while its version is unknown.</summary>
    private EventInput WithVersions(EventInput input, int? ownerId)
    {
        var data = catalogue.Data;
        string? Default(ContentKind kind, string id) =>
            data.Find(kind, id, null, ownerId)?.Version is { Length: > 0 } version ? version : null;
        return input with
        {
            TrackVersion = input.TrackVersion ?? Default(ContentKind.Track, input.TrackId),
            Cars = input.Cars.Select(c => c with { Version = c.Version ?? Default(ContentKind.Car, c.CarId) }).ToList(),
        };
    }

    /// <summary>Moves outdated mods to their new versions and gets the event ready.</summary>
    public async Task<EventDetail> UseNewVersionsAsync(int id, CurrentUser user)
    {
        await Gate.WaitAsync();
        try
        {
            await using var db = await dbs.CreateDbContextAsync();
            var row = await Editable(db, id, user);
            var input = Input(row);
            var data = catalogue.Data;
            string? Next(ContentKind kind, string mod, string? version)
            {
                if (version is null || data.Find(kind, mod, version) is not null) return version;
                var next = data.Find(kind, mod, null, data.ChangedBy(kind, mod, version) ?? row.OwnerId);
                if (next is null) return version;
                return next.Version == "" ? null : next.Version;
            }
            var moved = input with
            {
                TrackVersion = Next(ContentKind.Track, input.TrackId, input.TrackVersion),
                Cars = input.Cars.Select(c => c with { Version = Next(ContentKind.Car, c.CarId, c.Version) }).ToList(),
            };
            if (!moved.Items().SequenceEqual(input.Items())) row.State = EventState.Draft;
            row.InputJson = Json(moved);
            SetPreparing(row, true);
            await db.SaveChangesAsync();
            WriteCfg(row, moved);
            await activity.AddAsync($"{user.Name} moved {row.Name} to the new versions.");
        }
        finally { Gate.Release(); }
        prepareSignal.Wake();
        await notifier.EventsChanged();
        return Detail(await FindAsync(id), user);
    }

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
        var entries = row.BaseEntryIni is null ? EventIni.Entries(input, catalogue.Data, row.OwnerId) : IniFile.Parse(row.BaseEntryIni);
        entries.Save(Path.Combine(cfg, "entry_list.ini"));

        var welcome = Path.Combine(cfg, "welcome.txt");
        if (input.Settings.GetValueOrDefault(SettingsSchema.WelcomeMessage) is { Length: > 0 } text)
            File.WriteAllText(welcome, text);
        else if (File.Exists(welcome))
            File.Delete(welcome);
    }
}
