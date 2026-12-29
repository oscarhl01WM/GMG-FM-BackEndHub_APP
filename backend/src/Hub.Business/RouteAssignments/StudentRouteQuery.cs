namespace Hub.Business.RouteAssignments;

public sealed record StudentRouteUnitView(Guid UnitId, string Name, string? LinkedActivityName, bool IsReserved = false,
    Guid? LinkedActivityAssignmentId = null, bool IsExplicitlyExcluded = false);
public sealed record StudentRouteView(Guid RouteAssignmentId, Guid RouteVersionId, string Version, string Name, int VersionNumber, bool CanEdit,
    IReadOnlyList<StudentRouteUnitView> Units);
public sealed record StudentRouteQueryResult(string Code, StudentRouteView? Route = null);

/// <summary>Consulta la ruta vigente del negocio con permisos vigentes.</summary>
public interface IStudentRouteQuery
{
    Task<StudentRouteQueryResult> FindAsync(Guid actorId, Guid studentId, CancellationToken cancellationToken);
}
