namespace Hub.Business.ActivityTracking;

/// <summary>Parámetros de consulta de la tabla de seguimiento.</summary>
public sealed class ActivityTrackingRequest
{
    public string BusinessState { get; init; } = "Activo";
    public int Page { get; init; } = 1;
    public bool IncludeRetired { get; init; }
    public string? Coordination { get; init; }
    public string? Route { get; init; }
    public string? ActivityState { get; init; }
    public string? Student { get; init; }
    public string? Identification { get; init; }
    public string? Activity { get; init; }
    public string? Result { get; init; }
    public string? SpecialFields { get; init; }
}

public sealed record TrackingRoute(string State, string? Name = null, int? Version = null);
public sealed record TrackingValue(string State, string? Display = null);
public sealed record TrackingState(string State, string? Value = null);
public sealed record TrackingSpecialField(string Name, string State, string? Display = null);
public sealed record TrackingSpecialFields(string State, IReadOnlyList<TrackingSpecialField> Items);
public sealed record TrackingItem(Guid AssignmentId, Guid StudentId, bool Retired, string? Student, string? Identification,
    string? Coordination, string ActivityType, string Activity, TrackingRoute Route,
    TrackingState ActivityState, TrackingValue Result, TrackingSpecialFields SpecialFields);
public sealed record CoordinationOption(string Ref, string Label);
public sealed record RouteOption(Guid Ref, string Name, int Version);
public sealed record TrackingCacheStatus(bool Partial, bool Outdated, DateTimeOffset? OldestAffectedAtUtc);
public sealed record ActivityTrackingPage(IReadOnlyList<TrackingItem> Items, int Page, int PageSize,
    int TotalItems, int TotalPages, bool PageAdjusted, IReadOnlyList<CoordinationOption> CoordinationOptions,
    string SelectedCoordination, IReadOnlyList<RouteOption> RouteOptions, TrackingCacheStatus Cache);

/// <summary>Indica que una referencia opaca ya no representa una selección utilizable.</summary>
public sealed class TrackingReferenceStaleException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Protege referencias de coordinación sin convertirlas en permisos.</summary>
public interface ICoordinationReferenceService
{
    string Protect(Guid actorId, string ownerId);
    string? Unprotect(Guid actorId, string token);
}
