using Hub.Business.ActivityTypes;

namespace Hub.Business.Activities;

/// <summary>Sincroniza opciones por tipo sin interpretar fallos como listas vacías.</summary>
public sealed class SynchronizeActivitiesService(
    IActivityTypeRepository types,
    IActivitySourceReader source,
    IActivitySynchronizationStore store)
{
    public async Task<ActivitySynchronizationResult> SynchronizeAsync(Guid actorId, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty) throw new ArgumentException("El usuario es obligatorio.", nameof(actorId));
        var items = await types.ListAsync(cancellationToken);
        var errors = new List<ActivitySynchronizationError>();
        var updated = 0;
        var skipped = new List<ActivitySynchronizationError>();
        var processed = 0;

        foreach (var type in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<ActivityCriterion> criteria;
            try { criteria = ActivityTypeQueryService.ReadCriteria(type.DefaultCriteria); }
            catch (InvalidOperationException) { criteria = []; }
            if (criteria.Count != 1)
            {
                skipped.Add(new(type.Id, "missing_default_criterion", "El tipo no tiene un criterio válido.", type.Name));
                continue;
            }
            processed++;
            var generation = await store.ReserveGenerationAsync(type.Id, cancellationToken);
            var result = await source.ReadAsync(type.InternalName, type.PropertyType, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (result.Status == ActivitySourceReadStatus.NoOptions) continue;
            if (result.Status != ActivitySourceReadStatus.Available || result.Options is null)
            {
                errors.Add(SourceError(type.Id, type.Name, result.Status));
                continue;
            }

            var applied = await store.ApplyWithCriterionAsync(type.Id, generation, type.DefaultCriteria, result.Options, actorId, cancellationToken);
            if (applied == ActivitySynchronizationApplyResult.Updated) updated++;
            else if (applied == ActivitySynchronizationApplyResult.Obsolete)
                errors.Add(new(type.Id, "obsolete", "La respuesta fue reemplazada por una actualización posterior.", type.Name));
            else if (applied == ActivitySynchronizationApplyResult.Invalid)
                errors.Add(new(type.Id, "invalid_response", "La identidad de una opción no es válida.", type.Name));
            else if (applied == ActivitySynchronizationApplyResult.TypeChanged)
                errors.Add(new(type.Id, "type_changed", "El criterio cambió durante la sincronización. Inténtalo de nuevo.", type.Name));
            else if (applied == ActivitySynchronizationApplyResult.Conflict)
                errors.Add(new(type.Id, "conflict", "No se pudo guardar por cambios simultáneos.", type.Name));
        }

        var status = processed == 0 ? "empty" : errors.Count == 0 ? "completed" :
            errors.Count == processed ? "failed" : "completed_with_errors";
        return new(status, processed, updated, errors.Count, errors) { SkippedTypes = skipped.Count, Skipped = skipped };
    }

    private static ActivitySynchronizationError SourceError(Guid typeId, string typeName, ActivitySourceReadStatus status) => status switch
    {
        ActivitySourceReadStatus.NotFound => new(typeId, "property_not_found", "No se encontró la propiedad en HubSpot.", typeName),
        ActivitySourceReadStatus.Unavailable => new(typeId, "source_unavailable", "No se pudo consultar la propiedad.", typeName),
        ActivitySourceReadStatus.Unsupported => new(typeId, "unsupported_type", "El tipo de propiedad no está soportado.", typeName),
        ActivitySourceReadStatus.TypeChanged => new(typeId, "type_changed", "El tipo de propiedad cambió.", typeName),
        ActivitySourceReadStatus.InvalidInput => new(typeId, "invalid_configuration", "La configuración de la propiedad no es válida.", typeName),
        _ => new(typeId, "invalid_response", "La respuesta de HubSpot no es válida.", typeName)
    };
}
