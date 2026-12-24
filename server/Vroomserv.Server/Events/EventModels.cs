using Vroomserv.Server.Data;

namespace Vroomserv.Server.Events;

/// <summary>One car of an event: how many slots, and optionally a skin per slot.</summary>
public record CarPick(string CarId, int Count, List<string>? Skins);
public record BookingSession(bool Enabled, int Minutes);
public record OpenSession(bool Enabled, int Minutes, bool Open);
/// <param name="Mode">"laps" or "time".</param>
public record RaceSession(bool Enabled, string Mode, int Laps, int Minutes, int WaitSeconds, bool Open);
public record Sessions(BookingSession Booking, OpenSession Practice, OpenSession Qualify, RaceSession Race);
public record Weather(string Graphics, int? CspType, int Ambient, int Road, int AmbientVariation, int RoadVariation,
    int WindMin, int WindMax, int WindDirection, int WindDirectionVariation);
public record CspSettings(bool Required, int MinVersion);

public record EventInput(string Name, string TrackId, string LayoutId, List<CarPick> Cars, Sessions Sessions,
    string TimeOfDay, List<Weather> Weathers, CspSettings Csp, Dictionary<string, string> Settings);

public record EventSummary(int Id, string Name, EventState State, bool Running, string? Problem, string? Note,
    string TrackId, string LayoutId, string TrackName, string? LayoutName, string? PreviewUrl, int CarCount,
    int Slots, bool Imported, string? OwnerName, bool CanEdit, long DownloadBytes, bool WaitingForHelper);

public record EventDetail(int Id, string Name, EventState State, bool Running, string? Problem, string? Note,
    string TrackId, string LayoutId, string TrackName, string? LayoutName, string? PreviewUrl, int CarCount,
    int Slots, bool Imported, string? OwnerName, bool CanEdit, long DownloadBytes, bool WaitingForHelper,
    EventInput Input, Dictionary<string, string> CarNames)
    : EventSummary(Id, Name, State, Running, Problem, Note, TrackId, LayoutId, TrackName, LayoutName, PreviewUrl,
        CarCount, Slots, Imported, OwnerName, CanEdit, DownloadBytes, WaitingForHelper);
