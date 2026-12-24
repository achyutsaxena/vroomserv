using System.Text.Json.Serialization;
using Vroomserv.Server.Events;

namespace Vroomserv.Server.Racing;

public enum RaceState { Stopped, Starting, Running, Crashed }

public record Driver(string Name, string Car);
public record RaceCar(string Id, string Name, string? ThumbUrl, long? SizeBytes, bool Original);
public record RaceTrack(string Id, string Name, string? PreviewUrl, long? SizeBytes, bool Original);

public record RaceStatus(RaceState State, EventSummary? Event, List<RaceCar>? Cars, RaceTrack? Track,
    List<Driver> Drivers, int DriverCount, int Slots, string? Session, int? SecondsLeft, string? RaceLength,
    string? JoinUrl, string? JoinAddress, bool HasPassword, string? Message, DateTime UpdatedAt);

/// <summary>acServer's /INFO page. <c>session</c> is a position in <c>sessiontypes</c>.</summary>
public record AcInfo(int Clients, int Maxclients, int Session, int[]? Sessiontypes, int Timeleft);

/// <summary>acServer's /JSON|-1 page: one entry per slot.</summary>
public record AcEntries([property: JsonPropertyName("Cars")] AcEntry[]? Cars);
public record AcEntry(string? Model, string? DriverName, bool IsConnected);
