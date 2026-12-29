using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Vroomserv.Server.Catalogue;
using Vroomserv.Server.Web;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

public static class EventValidator
{
    public const int MaxSlots = 64;

    private static void Require([DoesNotReturnIf(false)] bool ok, string message)
    {
        if (!ok) throw ApiException.BadRequest(message);
    }

    private static void Range(int value, int min, int max, string what) =>
        Require(value >= min && value <= max, $"{what} must be between {min} and {max}.");

    private static bool OneLine(string? text, int max) =>
        text is not null && text.Length <= max && !text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    /// <summary>Checks everything that does not depend on the catalogue, and tidies the input.</summary>
    public static EventInput Shape(EventInput? input)
    {
        Require(input is { Cars: not null, Sessions: { Booking: not null, Practice: not null, Qualify: not null, Race: not null },
            Weathers: not null, Csp: not null, Settings: not null }, "Part of the event is missing.");
        var e = input! with
        {
            Name = input!.Name?.Trim() ?? "", LayoutId = input.LayoutId ?? "",
            TrackVersion = Version(input.TrackVersion),
            Cars = input.Cars.Select(c => c is null ? c! : c with { Version = Version(c.Version) }).ToList(),
        };

        Require(OneLine(e.Name, 80) && e.Name.Length > 0, "Give the event a name of up to 80 characters.");
        Require(ContentId.IsSafe(e.TrackId), "Choose a track.");
        Require(e.LayoutId == "" || ContentId.IsSafe(e.LayoutId), "That track layout is not valid.");

        Require(e.Cars.Count > 0, "Add at least one car.");
        Require(e.Cars.All(c => c is not null && ContentId.IsSafe(c.CarId)), "One of the cars is not valid.");
        Require(e.Cars.Select(c => c.CarId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == e.Cars.Count,
            "Each car can only be listed once.");
        foreach (var car in e.Cars)
        {
            Range(car.Count, 1, MaxSlots, "The number of each car");
            Require(car.Skins is null || car.Skins.Count <= MaxSlots && car.Skins.All(s => s is null || OneLine(s, 128)),
                "One of the skins is not valid.");
        }
        Range(e.Cars.Sum(c => c.Count), 1, MaxSlots, "The number of slots");

        var s = e.Sessions;
        Require(s.Practice.Enabled || s.Qualify.Enabled || s.Race.Enabled, "Turn on practice, qualifying or the race.");
        if (s.Booking.Enabled) Range(s.Booking.Minutes, 1, 1440, "Booking minutes");
        if (s.Practice.Enabled) Range(s.Practice.Minutes, 1, 1440, "Practice minutes");
        if (s.Qualify.Enabled) Range(s.Qualify.Minutes, 1, 1440, "Qualifying minutes");
        Require(s.Race.Mode is "laps" or "time", "The race is counted in laps or in time.");
        if (s.Race.Enabled)
        {
            if (s.Race.Mode == "laps") Range(s.Race.Laps, 1, 999, "Race laps");
            else Range(s.Race.Minutes, 1, 1440, "Race minutes");
            Range(s.Race.WaitSeconds, 0, 3600, "The wait before the race");
        }

        Require(TimeOnly.TryParseExact(e.TimeOfDay, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time),
            "The time of day looks like 14:00.");
        Range(e.Weathers.Count, 1, 10, "The number of weathers");
        foreach (var w in e.Weathers)
        {
            Require(w is not null && OneLine(w.Graphics, 64) && w.Graphics.Length > 0 &&
                w.Graphics.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'), "That weather is not valid.");
            if (w!.CspType is { } type) Range(type, 0, 100, "The weather type");
            else Require(time >= new TimeOnly(8, 0) && time <= new TimeOnly(18, 0),
                "Without a Custom Shaders Patch weather, the time must be between 08:00 and 18:00.");
            Range(w.Ambient, -30, 60, "Air temperature");
            Range(w.Road, -30, 80, "Road temperature");
            Range(w.AmbientVariation, 0, 50, "Air temperature variation");
            Range(w.RoadVariation, 0, 50, "Road temperature variation");
            Range(w.WindMin, 0, 200, "Wind speed");
            Range(w.WindMax, w.WindMin, 200, "Strongest wind");
            Range(w.WindDirection, 0, 360, "Wind direction");
            Range(w.WindDirectionVariation, 0, 360, "Wind direction variation");
        }
        if (e.Csp.Required) Range(e.Csp.MinVersion, 0, 100000, "The Custom Shaders Patch version");

        var settings = SettingsSchema.Defaults();
        foreach (var (key, value) in e.Settings)
        {
            Require(SettingsSchema.Fields.TryGetValue(key, out var field), "One of the settings is not known.");
            settings[key] = Setting(field!, value);
        }
        return e with { Settings = settings };
    }

    private static string? Version(string? version)
    {
        if (string.IsNullOrEmpty(version)) return null;
        Require(CatalogueStore.IsVersion(version), "One of the versions is not valid.");
        return version;
    }

    private static string Setting(SettingField field, string? value)
    {
        var message = $"{field.Label} is not valid.";
        Require(OneLine(value, 500), message);
        switch (field.Type)
        {
            case "toggle":
                Require(value is "0" or "1", message);
                break;
            case "select":
                Require(field.Options!.Any(o => o.Value == value), message);
                break;
            case "number":
                Require(int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) &&
                    n >= field.Min && n <= field.Max, $"{field.Label} must be between {field.Min} and {field.Max}.");
                break;
        }
        return value!;
    }

    /// <summary>Checks the track and cars against the catalogue.</summary>
    /// <param name="keptSkins">Skins the event already has, accepted even if the catalogue no longer lists them.</param>
    /// <param name="keptItems">Versions the event already has, accepted even when nobody has them any more.</param>
    public static void Content(EventInput input, int slots, CatalogueData catalogue, int? ownerId,
        ISet<string> keptSkins, HashSet<(ContentKind Kind, string Id, string? Version)> keptItems)
    {
        Entry Find(ContentKind kind, string id, string? version, string missing)
        {
            var any = catalogue.Find(kind, id, null, ownerId);
            Require(any is not null && any.Id == id, missing);
            var entry = catalogue.Find(kind, id, version, ownerId);
            if (entry is null && keptItems.Contains((kind, id, version))) entry = any;
            Require(entry is not null, $"Nobody shares that version of {any!.Name}.");
            return entry!;
        }

        var track = Find(ContentKind.Track, input.TrackId, input.TrackVersion, "That track is not in the catalogue.").Track!;
        Require(track.Layouts.Count > 0, $"{track.Name} has no layout that can be raced.");
        var layout = track.Layouts.FirstOrDefault(l => l.Id == input.LayoutId);
        Require(layout is not null, "That layout is not in the catalogue.");
        if (layout!.Pitboxes is { } pits and > 0)
            Require(slots <= pits, $"This track has room for {pits} cars.");
        Require(slots <= MaxSlots, $"An event can have {MaxSlots} slots at most.");

        foreach (var pick in input.Cars)
        {
            var car = Find(ContentKind.Car, pick.CarId, pick.Version,
                $"The car {pick.CarId} is not in the catalogue.").Car!;
            Require(car.Problem is null, $"{car.Name} cannot be used: {car.Problem}");
            foreach (var skin in pick.Skins ?? [])
                Require(string.IsNullOrEmpty(skin) || keptSkins.Contains(skin) || car.Skins.Any(s => s.Id == skin),
                    $"{car.Name} has no skin called {skin}.");
        }
    }
}
