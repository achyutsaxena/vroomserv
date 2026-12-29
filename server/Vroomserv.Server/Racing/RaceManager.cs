using System.Text.Json;
using Vroomserv.Server.Accounts;
using Vroomserv.Server.Activity;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Data;
using Vroomserv.Server.Events;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Racing;

/// <summary>Owns the one acServer process. Nothing starts by itself.</summary>
public class RaceManager(IAcServer acServer, AppOptions options, EventService events, CatalogueStore catalogue,
    ActivityLog activity, Notifier notifier, Connections connections, ILogger<RaceManager> log) : BackgroundService
{
    private const int OutputLines = 200;

    private readonly SemaphoreSlim _gate = new(1, 1);   // one start, stop or poll at a time
    private readonly Queue<string> _output = new();
    private IAcProcess? _process;
    private EventRow? _event;
    private EventInput? _input;
    private RaceState _state = RaceState.Stopped;
    private List<Driver> _drivers = [];
    private string? _session;
    private int? _secondsLeft;
    private int _slots;
    private string? _message;
    private DateTime _startedAt;
    private DateTime _updatedAt = DateTime.UtcNow;
    private string _lastPushed = "";
    private DateTime _lastPushedAt;

    public TimeSpan PollEvery { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public int? RunningEventId => _state is RaceState.Starting or RaceState.Running ? _event?.Id : null;

    /// <summary>The latest lines acServer printed.</summary>
    public IReadOnlyList<string> Output
    {
        get { lock (_output) return [.. _output]; }
    }

    public override Task StartAsync(CancellationToken cancel)
    {
        events.RunningId = () => RunningEventId;
        return base.StartAsync(cancel);
    }

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        try
        {
            while (true)
            {
                await Task.Delay(PollEvery, stopping);
                try { await PollAsync(stopping); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Race poll failed"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken cancel)
    {
        await base.StopAsync(cancel);
        _process?.Kill();
    }

    public async Task StartAsync(int eventId, bool confirm, CurrentUser user)
    {
        await _gate.WaitAsync();
        try
        {
            if (RunningEventId == eventId) return;
            await events.Gate.WaitAsync();
            try
            {
                var row = await events.FindAsync(eventId);
                if (row.State != EventState.Ready) throw ApiException.Conflict("Get the event ready first.", "notReady");
                if (acServer.Unavailable is { } why) throw ApiException.Conflict(why, "noRaceServer");
                var folder = options.EventPath(row.Id);

                var replaced = await ConfirmStopAsync(confirm);
                if (replaced is not null) KillCurrent();

                var configPath = Path.Combine(folder, "cfg", "server_cfg.ini");
                UsePorts(IniFile.Parse(File.ReadAllText(configPath)), configPath);

                Clear();
                _event = row;
                _input = EventService.Input(row);
                _slots = row.Slots;
                lock (_output) _output.Clear();
                _startedAt = DateTime.UtcNow;
                try
                {
                    _process = acServer.Start(folder, Append);
                    _state = RaceState.Starting;
                }
                catch (Exception e)
                {
                    log.LogError(e, "acServer could not be started");
                    _state = RaceState.Crashed;
                    _message = "The race server program could not be started: " + e.Message;
                }

                await activity.AddAsync(replaced is null
                    ? $"{user.Name} started {row.Name}."
                    : $"{user.Name} replaced {replaced} with {row.Name}.");
                if (_process is { } process) _ = WatchAsync(process);
            }
            finally { events.Gate.Release(); }
        }
        finally { _gate.Release(); }
        await PushAsync(force: true);
        await notifier.EventsChanged();
    }

    public async Task StopRaceAsync(bool confirm, CurrentUser user)
    {
        await _gate.WaitAsync();
        try
        {
            var stopped = await ConfirmStopAsync(confirm);
            if (stopped is null && _state != RaceState.Crashed) return;
            KillCurrent();
            Clear();
            if (stopped is not null) await activity.AddAsync($"{user.Name} stopped {stopped}.");
        }
        finally { _gate.Release(); }
        await PushAsync(force: true);
        await notifier.EventsChanged();
    }

    /// <summary>Clears a crashed race whose event was deleted.</summary>
    public async Task ForgetAsync(int eventId)
    {
        await _gate.WaitAsync();
        try
        {
            if (_event?.Id != eventId || RunningEventId is not null) return;
            Clear();
        }
        finally { _gate.Release(); }
        await PushAsync(force: true);
    }

    /// <summary>
    /// When a race is on, asks for confirmation if drivers are in it and returns its description;
    /// otherwise returns null.
    /// </summary>
    private async Task<string?> ConfirmStopAsync(bool confirm)
    {
        if (RunningEventId is null) return null;
        await ReadRaceAsync(CancellationToken.None);
        if (_drivers.Count == 0) return _event!.Name;
        if (!confirm)
        {
            var message = $"{_drivers.Count} driver(s) are in the race.";
            throw new ApiException(409, message,
                body: new { message, code = "driversConnected", drivers = _drivers });
        }
        return $"{_event!.Name} ({_drivers.Count} drivers connected)";
    }

    private void KillCurrent()
    {
        var process = _process;
        _process = null;   // tells the watcher this exit was wanted
        process?.Kill();
    }

    private void Clear()
    {
        _state = RaceState.Stopped;
        _event = null;
        _input = null;
        _drivers = [];
        _session = null;
        _secondsLeft = null;
        _message = null;
        _slots = 0;
        _updatedAt = DateTime.UtcNow;
    }

    /// <summary>The ports always come from the configuration, also for imported events.</summary>
    private void UsePorts(IniFile config, string path)
    {
        var server = config["SERVER"];
        var (tcp, udp, http) = (server.Get("TCP_PORT"), server.Get("UDP_PORT"), server.Get("HTTP_PORT"));
        if (tcp == options.RacePort.ToString() && udp == tcp && http == options.RaceHttpPort.ToString()) return;
        EventIni.SetPorts(server, options);
        config.Save(path);
    }

    private void Append(string line)
    {
        lock (_output)
        {
            _output.Enqueue(line);
            while (_output.Count > OutputLines) _output.Dequeue();
        }
    }

    private async Task WatchAsync(IAcProcess process)
    {
        await process.Exited;
        await _gate.WaitAsync();
        try
        {
            if (_process != process) return;   // stopped on purpose
            _process = null;
            Crashed($"The race server stopped by itself (exit code {process.ExitCode}).");
            await activity.AddAsync($"{_event!.Name} stopped unexpectedly (exit code {process.ExitCode}).");
        }
        finally { _gate.Release(); }
        await PushAsync(force: true);
        await notifier.EventsChanged();
    }

    private void Crashed(string message)
    {
        var last = Output.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        _state = RaceState.Crashed;
        _message = last is null ? message : $"{message} Last message: {last.Trim()}";
        _drivers = [];
        _session = null;
        _secondsLeft = null;
        _updatedAt = DateTime.UtcNow;
        log.LogWarning("{Message}", _message);
    }

    private async Task PollAsync(CancellationToken cancel)
    {
        await _gate.WaitAsync(cancel);
        try
        {
            if (_process is null || _process.HasExited) return;
            var answered = await ReadRaceAsync(cancel);
            if (!answered && _state == RaceState.Starting && DateTime.UtcNow - _startedAt > StartTimeout)
            {
                KillCurrent();
                Crashed("The race server did not answer after starting.");
            }
        }
        finally { _gate.Release(); }
        await PushAsync(force: false);
    }

    private async Task<bool> ReadRaceAsync(CancellationToken cancel)
    {
        try
        {
            var info = JsonSerializer.Deserialize<AcInfo>(
                await acServer.GetAsync("/INFO", cancel), JsonSerializerOptions.Web)!;
            var entries = JsonSerializer.Deserialize<AcEntries>(
                await acServer.GetAsync("/JSON|-1", cancel), JsonSerializerOptions.Web)!;
            _drivers = (entries.Cars ?? []).Where(c => c.IsConnected)
                .Select(c => new Driver(c.DriverName ?? "", CarEntry(c.Model ?? "")?.Name ?? c.Model ?? ""))
                .ToList();
            _slots = info.Maxclients;
            var types = info.Sessiontypes ?? [];
            _session = info.Session >= 0 && info.Session < types.Length
                ? types[info.Session] switch { 0 => "booking", 1 => "practice", 2 => "qualify", 3 => "race", _ => null }
                : null;
            // With nobody connected the clock runs below zero and the session waits.
            _secondsLeft = info.Timeleft >= 0 ? info.Timeleft : null;
            _state = RaceState.Running;
            _updatedAt = DateTime.UtcNow;
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException &&
            !cancel.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<RaceStatus> StatusAsync(CurrentUser user, string requestHost)
    {
        // Read the fields once; the event row is loaded again for its current name and owner.
        var (state, row, input, drivers) = (_state, _event, _input, _drivers);
        if (row is null || input is null)
            return new RaceStatus(state, null, null, null, [], 0, 0, null, null, null, null, null, false, null, _updatedAt);

        try { row = await events.FindAsync(row.Id); }
        catch (ApiException) { }

        var data = catalogue.Data;
        var cars = input.Cars.Select(pick => CarEntry(pick.CarId) is { } c
            ? new RaceCar(c.Id, c.Name, CatalogueStore.ThumbUrl(c.Car!.ThumbHash), c.SizeBytes, c.Original)
            : new RaceCar(pick.CarId, pick.CarId, null, null, false)).ToList();
        var shown = data.Find(ContentKind.Track, input.TrackId, input.TrackVersion, row.OwnerId)
            ?? data.Find(ContentKind.Track, input.TrackId, null, row.OwnerId);
        var track = shown is { } t
            ? new RaceTrack(t.Id, t.Name,
                CatalogueStore.ThumbUrl(t.Track!.Layouts.FirstOrDefault(l => l.Id == input.LayoutId)?.PreviewHash),
                t.SizeBytes, t.Original)
            : new RaceTrack(input.TrackId, input.TrackId, null, null, false);
        var race = input.Sessions.Race;
        var length = !race.Enabled ? null : race.Mode == "laps" ? $"{race.Laps} laps" : $"{race.Minutes} minutes";

        var on = state is RaceState.Starting or RaceState.Running;
        var host = string.IsNullOrWhiteSpace(options.JoinHost) ? requestHost : options.JoinHost;
        return new RaceStatus(state, events.Summary(row, user), cars, track, drivers, drivers.Count, _slots,
            _session, _secondsLeft, length,
            on ? $"acmanager://race/online/join?ip={host}&httpPort={options.RaceHttpPort}" : null,
            on ? $"{host}:{options.RaceHttpPort}" : null,
            input.Settings.GetValueOrDefault("SERVER.PASSWORD") is { Length: > 0 }, _message, _updatedAt);
    }

    /// <summary>The event's version of a car, or the default once nobody has that any more.</summary>
    private Entry? CarEntry(string id)
    {
        var version = _input?.Cars.FirstOrDefault(c => string.Equals(c.CarId, id, StringComparison.OrdinalIgnoreCase))?.Version;
        return catalogue.Data.Find(ContentKind.Car, id, version, _event?.OwnerId)
            ?? catalogue.Data.Find(ContentKind.Car, id, null, _event?.OwnerId);
    }

    /// <summary>Tells browsers, when something other than the countdown changed or 10 s have passed.</summary>
    private async Task PushAsync(bool force)
    {
        var now = $"{_state} {_event?.Id} {_slots} {_session} {_message} {string.Join('|', _drivers)}";
        if (!force && now == _lastPushed &&
            (_state == RaceState.Stopped || DateTime.UtcNow - _lastPushedAt < TimeSpan.FromSeconds(10)))
            return;
        _lastPushed = now;
        _lastPushedAt = DateTime.UtcNow;
        foreach (var viewer in connections.All())
            await notifier.RaceChanged(viewer.ConnectionId, await StatusAsync(viewer.User, viewer.Host));
    }
}
