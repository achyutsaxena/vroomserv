using Vroomserv.Server.Data;
using Vroomserv.Shared;

namespace Vroomserv.Server.Events;

/// <summary>One car of an event: how many slots, and optionally a skin per slot.</summary>
public record CarPick(string CarId, int Count, List<string>? Skins, string? Version = null);
public record BookingSession(bool Enabled, int Minutes);
public record OpenSession(bool Enabled, int Minutes, bool Open);
/// <param name="Mode">"laps" or "time".</param>
public record RaceSession(bool Enabled, string Mode, int Laps, int Minutes, int WaitSeconds, bool Open);
public record Sessions(BookingSession Booking, OpenSession Practice, OpenSession Qualify, RaceSession Race);
public record Weather(string Graphics, int? CspType, int Ambient, int Road, int AmbientVariation, int RoadVariation,
    int WindMin, int WindMax, int WindDirection, int WindDirectionVariation);
public record CspSettings(bool Required, int MinVersion);

public record EventInput(string Name, string TrackId, string LayoutId, List<CarPick> Cars, Sessions Sessions,
    string TimeOfDay, List<Weather> Weathers, CspSettings Csp, Dictionary<string, string> Settings,
    string? TrackVersion = null)
{
    /// <summary>The track, then the cars. A null version matches any.</summary>
    public IEnumerable<(ContentKind Kind, string Id, string? Version)> Items() =>
        Cars.Select(c => (ContentKind.Car, c.CarId, c.Version)).Prepend((ContentKind.Track, TrackId, TrackVersion));
}

/// <summary>A mod in the event's version that nobody has any more.</summary>
public record Outdated(ContentKind Kind, string Id, string Name, int? ChangedBy, bool HasNew);
/// <summary>A mod the signed-in user has in another version than the event.</summary>
public record Different(ContentKind Kind, string Id, string Name, string Version);

public record EventSummary(int Id, string Name, EventState State, bool Running, string? Problem, string? Note,
    string TrackId, string LayoutId, string TrackName, string? LayoutName, string? PreviewUrl, int CarCount,
    int Slots, bool Imported, string? OwnerName, bool CanEdit, long DownloadBytes, bool WaitingForFiles,
    List<Outdated> Outdated, List<Different> Different);

public record EventDetail(int Id, string Name, EventState State, bool Running, string? Problem, string? Note,
    string TrackId, string LayoutId, string TrackName, string? LayoutName, string? PreviewUrl, int CarCount,
    int Slots, bool Imported, string? OwnerName, bool CanEdit, long DownloadBytes, bool WaitingForFiles,
    List<Outdated> Outdated, List<Different> Different, EventInput Input, Dictionary<string, string> CarNames)
    : EventSummary(Id, Name, State, Running, Problem, Note, TrackId, LayoutId, TrackName, LayoutName, PreviewUrl,
        CarCount, Slots, Imported, OwnerName, CanEdit, DownloadBytes, WaitingForFiles, Outdated, Different);
