using Hub.Business.Routes;

namespace Hub.Business.RouteAssignments;

/// <summary>Adapta la lectura de versiones RUT-02 para la revisión de asignaciones.</summary>
/// <remarks>La configuración debe verificarse por separado y la confirmación debe releer bajo el protocolo transaccional acordado.</remarks>
public sealed class RouteVersionSource(IRouteStore routes) : IRouteAssignmentVersionSource
{
    public async Task<RouteVersionSnapshot?> FindAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var version = await routes.FindAsync(versionId, cancellationToken);
        if (version is null) return null;
        var activities = version.Activities.Select(x => new ConcreteRouteUnit(
            x.ElementId, x.ActivityId, x.TypeId, x.Position, x.AvailableForSelection, false, version.VersionId)).ToArray();
        var requirements = version.Requirements.Select(x => new RouteRequirementUnit(
            x.ElementId, x.TypeId, x.Position, version.VersionId)).ToArray();
        return new(version.RouteId, version.VersionId, version.VersionNumber, version.Name, version.IsActive,
            version.Version, Array.AsReadOnly(activities), Array.AsReadOnly(requirements));
    }
}
