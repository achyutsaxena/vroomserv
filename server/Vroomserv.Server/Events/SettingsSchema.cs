namespace Vroomserv.Server.Events;

public record SettingOption(string Value, string Label);

/// <param name="Key">"SECTION.KEY" in server_cfg.ini.</param>
/// <param name="Type">number, toggle, select, text or secret.</param>
public record SettingField(string Key, string Label, string Type, string Default, string? Help = null,
    double? Min = null, double? Max = null, double? Step = null, string? Unit = null,
    IReadOnlyList<SettingOption>? Options = null);

public record SettingGroup(string Title, IReadOnlyList<SettingField> Fields);

/// <summary>Every setting of the Advanced section, listed once, with the values a new event starts with.</summary>
public static class SettingsSchema
{
    public const string DynamicTrackEnabled = "DYNAMIC_TRACK.ENABLED";
    public const string WelcomeMessage = "SERVER.WELCOME_MESSAGE";

    private static SettingField Number(string key, string label, int value, int min, int max,
        string? unit = null, string? help = null) =>
        new(key, label, "number", value.ToString(), help, min, max, 1, unit);

    private static SettingField Toggle(string key, string label, bool on, string? help = null) =>
        new(key, label, "toggle", on ? "1" : "0", help);

    private static SettingField Select(string key, string label, string value, string? help,
        params (string Value, string Label)[] options) =>
        new(key, label, "select", value, help, Options: options.Select(o => new SettingOption(o.Value, o.Label)).ToList());

    private static SettingField Assist(string key, string label) =>
        Select(key, label, "2", null, ("0", "Not allowed"), ("1", "As the car was built"), ("2", "Allowed"));

    public static readonly IReadOnlyList<SettingGroup> Groups =
    [
        new("Driving aids",
        [
            Assist("SERVER.ABS_ALLOWED", "ABS"),
            Assist("SERVER.TC_ALLOWED", "Traction control"),
            Toggle("SERVER.STABILITY_ALLOWED", "Stability control", false),
            Toggle("SERVER.AUTOCLUTCH_ALLOWED", "Automatic clutch", true),
            Toggle("SERVER.TYRE_BLANKETS_ALLOWED", "Tyre blankets", true, "Tyres start warm."),
            Toggle("SERVER.FORCE_VIRTUAL_MIRROR", "Always show the virtual mirror", true),
        ]),
        new("Realism",
        [
            Number("SERVER.FUEL_RATE", "Fuel use", 100, 0, 1000, "%"),
            Number("SERVER.DAMAGE_MULTIPLIER", "Damage", 0, 0, 400, "%"),
            Number("SERVER.TYRE_WEAR_RATE", "Tyre wear", 100, 0, 1000, "%"),
            Number("SERVER.ALLOWED_TYRES_OUT", "Tyres allowed off the track", 2, -1, 4, help: "-1 means no limit."),
            Number("SERVER.MAX_BALLAST_KG", "Largest ballast a driver may add", 0, 0, 500, "kg"),
            new("SERVER.LEGAL_TYRES", "Allowed tyres", "text", "", "Short tyre names split by ; such as SM;M;H. Empty allows all."),
            Number("SERVER.TIME_OF_DAY_MULT", "Time passing speed", 1, 0, 60, "x"),
        ]),
        new("Race rules",
        [
            Select("SERVER.START_RULE", "Jump start", "2", null,
                ("0", "Car is locked until the start"), ("1", "Sent back to the pits"), ("2", "Drive-through penalty")),
            Toggle("SERVER.RACE_GAS_PENALTY_DISABLED", "No penalty for cutting the track", false),
            Toggle("SERVER.RACE_EXTRA_LAP", "Extra lap after a timed race", false),
            Number("SERVER.RACE_OVER_TIME", "Time to finish after the winner", 60, 0, 3600, "seconds"),
            Number("SERVER.RESULT_SCREEN_TIME", "Results screen", 60, 0, 3600, "seconds"),
            Number("SERVER.REVERSED_GRID_RACE_POSITIONS", "Reversed grid for a second race", 0, -1, 64,
                help: "0 is off, -1 reverses everyone, another number reverses that many places."),
            Number("SERVER.RACE_PIT_WINDOW_START", "Pit window opens", 0, 0, 10000, help: "Lap or minute. 0 is no window."),
            Number("SERVER.RACE_PIT_WINDOW_END", "Pit window closes", 0, 0, 10000, help: "Lap or minute. 0 is no window."),
            Number("SERVER.QUALIFY_MAX_WAIT_PERC", "Qualifying lap may run over by", 120, 0, 1000, "%"),
            Number("SERVER.MAX_CONTACTS_PER_KM", "Kick after this many contacts per km", -1, -1, 1000, help: "-1 is never."),
        ]),
        new("Joining",
        [
            new("SERVER.PASSWORD", "Join password", "secret", "", "Empty means no password."),
            new("SERVER.ADMIN_PASSWORD", "In-game admin password", "secret", ""),
            new(WelcomeMessage, "Welcome message", "text", "", "Shown to drivers when they join."),
            Toggle("SERVER.PICKUP_MODE_ENABLED", "Join at any time", true, "Turned off automatically when booking is used."),
            Toggle("SERVER.LOCKED_ENTRY_LIST", "Only listed drivers", false),
            Toggle("SERVER.LOOP_MODE", "Start again after the race", true),
            Toggle("SERVER.REGISTER_TO_LOBBY", "Show in the public lobby", false, "Keep off for a private group."),
        ]),
        new("Voting and kicking",
        [
            Number("SERVER.KICK_QUORUM", "Votes needed to kick", 87, 0, 100, "%"),
            Number("SERVER.VOTING_QUORUM", "Votes needed to skip a session", 80, 0, 100, "%"),
            Number("SERVER.VOTE_DURATION", "Time to vote", 20, 0, 600, "seconds"),
            Select("SERVER.BLACKLIST_MODE", "A kicked driver", "1", null,
                ("0", "Can rejoin"), ("1", "Must wait for a restart"), ("2", "Is banned")),
        ]),
        new("Track grip",
        [
            Toggle(DynamicTrackEnabled, "Grip builds up", true),
            Number("DYNAMIC_TRACK.SESSION_START", "Starting grip", 85, 0, 100, "%"),
            Number("DYNAMIC_TRACK.RANDOMNESS", "Random change", 2, 0, 100, "%"),
            Number("DYNAMIC_TRACK.LAP_GAIN", "Laps to gain 1% grip", 1, 1, 1000),
            Number("DYNAMIC_TRACK.SESSION_TRANSFER", "Grip kept for the next session", 90, 0, 100, "%"),
        ]),
        new("Network",
        [
            Number("SERVER.CLIENT_SEND_INTERVAL_HZ", "Updates per second", 18, 10, 120, "Hz"),
        ]),
    ];

    public static readonly IReadOnlyDictionary<string, SettingField> Fields =
        Groups.SelectMany(g => g.Fields).ToDictionary(f => f.Key);

    public static Dictionary<string, string> Defaults() => Fields.Values.ToDictionary(f => f.Key, f => f.Default);

    public static bool IsSecret(string key) => Fields.TryGetValue(key, out var f) && f.Type == "secret";
}
