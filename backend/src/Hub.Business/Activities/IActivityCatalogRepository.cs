namespace Hub.Business.Activities;

/// <summary>Consulta el catálogo sin exponer su representación persistida.</summary>
public interface IActivityCatalogRepository
{
    Task<IReadOnlyList<ActivityListItem>> ListAsync(CancellationToken cancellationToken);
    Task<ActivityDetail?> FindAsync(Guid id, CancellationToken cancellationToken);
    Task<ActivityConfigurationWriteResult> UpdateAsync(Guid id, byte[] expectedVersion, string specialProperties, string criteria,
        string? companyInternalName, Guid actorId, CancellationToken cancellationToken);
}
