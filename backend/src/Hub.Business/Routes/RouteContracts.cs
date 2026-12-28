namespace Hub.Business.Routes;

/// <summary>Proyecciones mínimas para seleccionar actividades en rutas.</summary>
public sealed record RouteTypeOption(Guid Id, string Name, bool IsPlaceholder);
public sealed record RouteActivityOption(Guid Id, string Name, Guid TypeId, string TypeName, bool IsPlaceholder);
public sealed record RouteActivityInput(Guid ActivityId, int Position, Guid? SourceElementId = null);
public sealed record RouteRequirementInput(Guid TypeId, int Position, Guid? SourceElementId = null);
public sealed record RouteWriteInput(string? Name, IReadOnlyList<RouteActivityInput>? Activities,
    IReadOnlyList<RouteRequirementInput>? Requirements);
public sealed record RouteCopyInput(string? SourceVersion, string? Name, IReadOnlyList<RouteActivityInput>? Activities,
    IReadOnlyList<RouteRequirementInput>? Requirements);
public sealed record RouteStatusInput(string? Version, bool IsActive);
public sealed record RouteActivityView(Guid ElementId, Guid ActivityId, string Name, Guid TypeId,
    bool AvailableForSelection, int Position, bool IsPlaceholder);
public sealed record RouteRequirementView(Guid ElementId, Guid TypeId, string Name, int Position);
public sealed record RouteVersionView(Guid RouteId, Guid VersionId, int VersionNumber, string Name, bool IsActive,
    Guid? BasedOnVersionId, Guid CreatedBy, DateTimeOffset CreatedAt, string Version,
    IReadOnlyList<RouteActivityView> Activities, IReadOnlyList<RouteRequirementView> Requirements);
public sealed record OmittedRouteActivity(Guid ActivityId, string Name);
public sealed record RouteCopyPreview(RouteVersionView Source, IReadOnlyList<RouteActivityView> Activities,
    IReadOnlyList<RouteRequirementView> Requirements, IReadOnlyList<OmittedRouteActivity> OmittedActivities,
    IReadOnlyList<Guid> RepetitionConflicts);
public sealed record RouteWriteResult(string Code, RouteVersionView? Version = null,
    IReadOnlyList<OmittedRouteActivity>? OmittedActivities = null);
