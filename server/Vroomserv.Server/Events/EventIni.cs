using System.Globalization;
using System.Text.RegularExpressions;
using Vroomserv.Server.Catalogue;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

/// <summary>Turns an event into server_cfg.ini and entry_list.ini, and back.</summary>
public static partial class EventIni
{
    public static EventInput Usual() => new(
        "", "", "", [],
        new Sessions(new(false, 10), new(false, 10, true), new(true, 15, true), new(true, "laps", 7, 12, 60, true)),
        "13:00",
        [new Weather("3_clear", null, 18, 6, 2, 1, 0, 0, 0, 0)],
        new CspSettings(true, 2000),
        SettingsSchema.Defaults());

    public static string Track(EventInput input) =>
        input.Csp.Required ? $"csp/{input.Csp.MinVersion}/../D/../{input.TrackId}" : input.TrackId;

    public static int SecondsOfDay(string timeOfDay) =>
        (int)TimeOnly.ParseExact(timeOfDay, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan().TotalSeconds;

    public static int SunAngle(string timeOfDay) =>
        (int)Math.Clamp(Math.Round((SecondsOfDay(timeOfDay) / 3600.0 - 13) * 16), -80, 80);

    /// <param name="baseIni">The imported file to start from, or null for an event made in the app.</param>
    public static IniFile Server(EventInput input, int slots, IniFile? baseIni, AppOptions options)
    {
        var ini = baseIni ?? new IniFile();
        var server = ini["SERVER"];
        server.Set("NAME", input.Name)
            .Set("CARS", string.Join(';', input.Cars.Select(c => c.CarId).Distinct()))
            .Set("TRACK", Track(input))
            .Set("CONFIG_TRACK", input.LayoutId)
            .Set("MAX_CLIENTS", slots)
            .Set("SUN_ANGLE", SunAngle(input.TimeOfDay));
        SetPorts(server, options);
        if (!server.Has("SLEEP_TIME")) server.Set("SLEEP_TIME", 1);
        if (!server.Has("NUM_THREADS")) server.Set("NUM_THREADS", 2);
        if (!server.Has("UDP_PLUGIN_LOCAL_PORT")) server.Set("UDP_PLUGIN_LOCAL_PORT", "");

        foreach (var (key, value) in input.Settings)
        {
            if (!key.StartsWith("SERVER.") || key == SettingsSchema.WelcomeMessage) continue;
            var name = key["SERVER.".Length..];
            // An unused setting is left out, unless the file already had it.
            var unused = value == "" || (value == "0" && name.StartsWith("RACE_PIT_WINDOW"));
            if (unused && !server.Has(name)) continue;
            server.Set(name, value);
        }
        // Booking only works when drivers cannot just drop in.
        if (input.Sessions.Booking.Enabled) server.Set("PICKUP_MODE_ENABLED", 0);

        if (input.Settings.GetValueOrDefault(SettingsSchema.WelcomeMessage) is { Length: > 0 })
            server.Set("WELCOME_MESSAGE", "cfg/welcome.txt");
        else
            server.Remove("WELCOME_MESSAGE");

        SetWeathers(ini, input);
        SetSessions(ini, input);

        if (input.Settings.GetValueOrDefault(SettingsSchema.DynamicTrackEnabled, "1") == "1")
        {
            var track = ini["DYNAMIC_TRACK"];
            foreach (var (key, value) in input.Settings)
                if (key.StartsWith("DYNAMIC_TRACK.") && key != SettingsSchema.DynamicTrackEnabled)
                    track.Set(key["DYNAMIC_TRACK.".Length..], value);
        }
        else ini.Remove("DYNAMIC_TRACK");

        if (baseIni is null) ini["DATA"].Set("WELCOME_PATH", "");
        return ini;
    }

    public static void SetPorts(IniFile.Section server, AppOptions options) => server
        .Set("UDP_PORT", options.RacePort)
        .Set("TCP_PORT", options.RacePort)
        .Set("HTTP_PORT", options.RaceHttpPort);

    private static void SetWeathers(IniFile ini, EventInput input)
    {
        var old = ini.Sections.Where(s => s.Name.StartsWith("WEATHER_", StringComparison.OrdinalIgnoreCase)).ToList();
        var at = old.Count > 0 ? ini.Sections.IndexOf(old[0]) : ini.Sections.Count;
        old.ForEach(s => ini.Sections.Remove(s));
        var mult = input.Settings.GetValueOrDefault("SERVER.TIME_OF_DAY_MULT", "1");

        for (var i = 0; i < input.Weathers.Count; i++)
        {
            var w = input.Weathers[i];
            var section = i < old.Count ? old[i] : new IniFile.Section($"WEATHER_{i}");
            section.Name = $"WEATHER_{i}";
            var graphics = w.Graphics;
            if (w.CspType is { } type)
            {
                // Keep imported text (which has no time) when neither the type nor the time was changed.
                var current = section.Get("GRAPHICS");
                var unchanged = current == $"{w.Graphics}_type={type}" && SunAngle(input.TimeOfDay) == 0;
                graphics = unchanged ? current! : $"{w.Graphics}_type={type}_time={SecondsOfDay(input.TimeOfDay)}_mult={mult}";
            }
            section.Set("GRAPHICS", graphics)
                .Set("BASE_TEMPERATURE_AMBIENT", w.Ambient)
                .Set("BASE_TEMPERATURE_ROAD", w.Road)
                .Set("VARIATION_AMBIENT", w.AmbientVariation)
                .Set("VARIATION_ROAD", w.RoadVariation)
                .Set("WIND_BASE_SPEED_MIN", w.WindMin)
                .Set("WIND_BASE_SPEED_MAX", w.WindMax)
                .Set("WIND_BASE_DIRECTION", w.WindDirection)
                .Set("WIND_VARIATION_DIRECTION", w.WindDirectionVariation);
            ini.Sections.Insert(at + i, section);
        }
    }

    private static void SetSessions(IniFile ini, EventInput input)
    {
        var s = input.Sessions;
        if (s.Booking.Enabled) ini["BOOK"].Set("NAME", "Booking").Set("TIME", s.Booking.Minutes);
        else ini.Remove("BOOK");

        Open("PRACTICE", "Practice", s.Practice);
        Open("QUALIFY", "Qualification", s.Qualify);

        if (s.Race.Enabled)
        {
            var race = ini["RACE"];
            if (!race.Has("NAME")) race.Set("NAME", "Race");
            // 1 and 2 both allow joining; 2 is the usual one.
            var open = !s.Race.Open ? "0" : race.Get("IS_OPEN") is "1" ? "1" : "2";
            var laps = s.Race.Mode == "laps";
            race.Set("TIME", laps ? 0 : s.Race.Minutes)
                .Set("IS_OPEN", open)
                .Set("WAIT_TIME", s.Race.WaitSeconds)
                .Set("LAPS", laps ? s.Race.Laps : 0);
        }
        else ini.Remove("RACE");

        void Open(string name, string title, OpenSession session)
        {
            if (!session.Enabled)
            {
                ini.Remove(name);
                return;
            }
            var section = ini[name];
            if (!section.Has("NAME")) section.Set("NAME", title);
            section.Set("TIME", session.Minutes).Set("IS_OPEN", session.Open ? 1 : 0);
        }
    }

    /// <summary>One [CAR_n] per slot. Slots without a chosen skin get different skins of that car.</summary>
    public static IniFile Entries(EventInput input, CatalogueData catalogue, int? ownerId)
    {
        var ini = new IniFile();
        var slot = 0;
        foreach (var pick in input.Cars)
        {
            var chosen = Enumerable.Range(0, pick.Count)
                .Select(i => pick.Skins is not null && i < pick.Skins.Count ? pick.Skins[i] ?? "" : "").ToList();
            var entry = catalogue.Find(ContentKind.Car, pick.CarId, pick.Version, ownerId)
                ?? catalogue.Find(ContentKind.Car, pick.CarId, null, ownerId);
            var all = entry?.Car!.Skins.Select(s => s.Id).ToList() ?? [];
            var free = all.Except(chosen).ToList();
            if (free.Count == 0) free = all;
            var next = 0;
            foreach (var skin in chosen)
            {
                ini[$"CAR_{slot++}"]
                    .Set("MODEL", pick.CarId)
                    .Set("SKIN", skin != "" || free.Count == 0 ? skin : free[next++ % free.Count])
                    .Set("SPECTATOR_MODE", 0)
                    .Set("DRIVERNAME", "")
                    .Set("TEAM", "")
                    .Set("GUID", "")
                    .Set("BALLAST", 0)
                    .Set("RESTRICTOR", 0);
            }
        }
        return ini;
    }

    /// <summary>Reads an existing event. Settings the files do not mention get the usual values.</summary>
    public static (EventInput Input, int Slots) Read(string name, IniFile server, IniFile entries, string eventFolder)
    {
        var s = server["SERVER"];
        var usual = Usual();

        var track = s.Get("TRACK") ?? "";
        var csp = new CspSettings(false, usual.Csp.MinVersion);
        if (CspTrack().Match(track) is { Success: true } m)
        {
            csp = new CspSettings(true, Int(m.Groups[1].Value, usual.Csp.MinVersion));
            track = m.Groups[2].Value;
        }

        var cars = entries.Sections.Where(e => e.Name.StartsWith("CAR_", StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Get("MODEL") is { Length: > 0 })
            .GroupBy(e => e.Get("MODEL")!)
            .Select(g => new CarPick(g.Key, g.Count(), g.Select(e => e.Get("SKIN") ?? "").ToList()))
            .ToList();
        var slots = Int(s.Get("MAX_CLIENTS"), cars.Sum(c => c.Count));

        var timeOfDay = TimeFromSun(Int(s.Get("SUN_ANGLE"), 0));
        var weathers = new List<Weather>();
        foreach (var w in server.Sections.Where(w => w.Name.StartsWith("WEATHER_", StringComparison.OrdinalIgnoreCase)))
        {
            var graphics = w.Get("GRAPHICS") ?? "3_clear";
            int? type = null;
            if (CspWeather().Match(graphics) is { Success: true } g)
            {
                graphics = g.Groups[1].Value;
                type = Int(g.Groups[2].Value, 0);
                if (g.Groups[3].Success)
                    timeOfDay = TimeOnly.MinValue.Add(TimeSpan.FromSeconds(Int(g.Groups[3].Value, 46800) % 86400))
                        .ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            weathers.Add(new Weather(graphics, type,
                Int(w.Get("BASE_TEMPERATURE_AMBIENT"), 18), Int(w.Get("BASE_TEMPERATURE_ROAD"), 6),
                Int(w.Get("VARIATION_AMBIENT"), 2), Int(w.Get("VARIATION_ROAD"), 1),
                Int(w.Get("WIND_BASE_SPEED_MIN"), 0), Int(w.Get("WIND_BASE_SPEED_MAX"), 0),
                Int(w.Get("WIND_BASE_DIRECTION"), 0), Int(w.Get("WIND_VARIATION_DIRECTION"), 0)));
        }

        var book = server.Find("BOOK");
        var practice = server.Find("PRACTICE");
        var qualify = server.Find("QUALIFY");
        var race = server.Find("RACE");
        var laps = Int(race?.Get("LAPS"), 0);
        var minutes = Int(race?.Get("TIME"), 0);
        var sessions = new Sessions(
            new(book is not null, Int(book?.Get("TIME"), usual.Sessions.Booking.Minutes)),
            new(practice is not null, Int(practice?.Get("TIME"), usual.Sessions.Practice.Minutes), practice?.Get("IS_OPEN") != "0"),
            new(qualify is not null, Int(qualify?.Get("TIME"), usual.Sessions.Qualify.Minutes), qualify?.Get("IS_OPEN") != "0"),
            new(race is not null, race is null || laps > 0 ? "laps" : "time",
                laps > 0 ? laps : usual.Sessions.Race.Laps,
                minutes > 0 ? minutes : usual.Sessions.Race.Minutes,
                Int(race?.Get("WAIT_TIME"), usual.Sessions.Race.WaitSeconds), race?.Get("IS_OPEN") != "0"));

        var settings = SettingsSchema.Defaults();
        foreach (var key in settings.Keys.ToList())
        {
            var (section, k) = (key[..key.IndexOf('.')], key[(key.IndexOf('.') + 1)..]);
            if (server.Find(section)?.Get(k) is { } value) settings[key] = value.Trim();
        }
        settings[SettingsSchema.DynamicTrackEnabled] = server.Find("DYNAMIC_TRACK") is null ? "0" : "1";
        settings[SettingsSchema.WelcomeMessage] = ReadWelcome(eventFolder, s.Get("WELCOME_MESSAGE"));

        var input = new EventInput(name, track, s.Get("CONFIG_TRACK") ?? "", cars, sessions, timeOfDay,
            weathers.Count > 0 ? weathers : usual.Weathers, csp, settings);
        return (input, slots);
    }

    private static string ReadWelcome(string folder, string? file)
    {
        if (string.IsNullOrWhiteSpace(file)) return "";
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, file));
        if (!path.StartsWith(root, StringComparison.Ordinal) || !File.Exists(path)) return "";
        var text = string.Join(' ', File.ReadLines(path)).Trim();
        return new string(text.Where(c => !char.IsControl(c)).Take(500).ToArray());
    }

    private static string TimeFromSun(int sunAngle) =>
        TimeOnly.MinValue.Add(TimeSpan.FromMinutes(Math.Round(Math.Clamp(sunAngle / 16.0 + 13, 0, 23.9) * 60)))
            .ToString("HH:mm", CultureInfo.InvariantCulture);

    private static int Int(string? text, int fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? (int)value : fallback;

    [GeneratedRegex(@"\Acsp/(\d+)/(?:\.\./[A-Za-z]/\.\./)?(.+)\z")]
    private static partial Regex CspTrack();

    [GeneratedRegex(@"\A(.+?)_type=(\d+)(?:_time=(\d+))?(?:_mult=[\d.]+)?\z")]
    private static partial Regex CspWeather();
}
