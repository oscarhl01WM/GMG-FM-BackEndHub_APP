using Hub.Business.Activities;

namespace Hub.Business.RouteAssignments;

/// <summary>Consulta la configuración de actividades concretas sin descartar las ocultas.</summary>
/// <remarks>La confirmación debe volver a consultar bajo el protocolo transaccional compartido.</remarks>
public sealed class AssignmentCatalogSource(IActivityCatalogRepository catalog) : IRouteAssignmentCatalogSource
{
    public async Task<IReadOnlyList<AssignmentCatalogActivity>> FindAsync(
        IReadOnlyCollection<Guid> activityIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activityIds);
        var result = new List<AssignmentCatalogActivity>();
        foreach (var id in activityIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await catalog.FindAsync(id, cancellationToken);
            if (item is not null)
                result.Add(new(item.Id, item.TypeId, item.AvailableForSelection,
                    string.Equals(item.ConfigurationStatus, "ready", StringComparison.Ordinal), item.Version));
        }
        return result.AsReadOnly();
    }
}
