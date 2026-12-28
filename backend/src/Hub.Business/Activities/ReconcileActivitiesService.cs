using Hub.Models.Activities;

namespace Hub.Business.Activities;

/// <summary>Resultado de reconciliar datos de origen sin alterar configuración local.</summary>
public sealed record ActivityReconciliationResult(IReadOnlyList<Activity> Activities, int Created, int Updated);

/// <summary>Calcula los cambios de una respuesta validada sin acceder al proveedor ni a la base de datos.</summary>
public sealed class ReconcileActivitiesService(Func<Guid> createId)
{
    private readonly Func<Guid> createId = createId ?? throw new ArgumentNullException(nameof(createId));

    /// <summary>Conserva identidad e información de creación y atribuye solo los cambios confirmados.</summary>
    public ActivityReconciliationResult Reconcile(
        Guid typeId,
        IReadOnlyList<Activity> previous,
        IReadOnlyList<ActivitySourceOption> incoming,
        Guid actorId,
        DateTimeOffset occurredAt,
        bool isValid)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(incoming);
        if (typeId == Guid.Empty) throw new ArgumentException("El tipo es obligatorio.", nameof(typeId));
        if (actorId == Guid.Empty) throw new ArgumentException("El usuario es obligatorio.", nameof(actorId));
        if (!isValid) throw new InvalidOperationException("La respuesta de opciones no es válida.");

        var storedValues = new HashSet<string>(StringComparer.Ordinal);
        var usedIds = new HashSet<Guid>();
        foreach (var activity in previous)
        {
            if (activity is null || activity.TypeId != typeId || activity.Id == Guid.Empty ||
                activity.SourceValue is null ||
                !storedValues.Add(activity.SourceValue) || !usedIds.Add(activity.Id))
                throw new ArgumentException("Las actividades anteriores no son válidas para el tipo.", nameof(previous));
        }

        var remoteByValue = new Dictionary<string, ActivitySourceOption>(StringComparer.Ordinal);
        foreach (var option in incoming)
        {
            if (option is null || option.Value is null ||
                option.Label is null || !remoteByValue.TryAdd(option.Value, option))
                throw new ArgumentException("La lista de opciones no es válida.", nameof(incoming));
        }

        var now = occurredAt.ToUniversalTime();
        var activities = new List<Activity>(previous.Count + incoming.Count);
        var updated = 0;
        foreach (var activity in previous)
        {
            var found = remoteByValue.TryGetValue(activity.SourceValue, out var option);
            var name = found ? option!.Label : activity.Name;
            var available = found && !option!.Hidden;
            if (name != activity.Name || available != activity.AvailableForSelection)
            {
                activities.Add(activity with
                {
                    Name = name,
                    AvailableForSelection = available,
                    LastEditedBy = actorId,
                    LastEditedAt = now
                });
                updated++;
            }
            else
            {
                activities.Add(activity);
            }
        }

        var created = 0;
        foreach (var option in incoming)
        {
            if (storedValues.Contains(option.Value)) continue;
            var id = createId();
            if (id == Guid.Empty || !usedIds.Add(id))
                throw new InvalidOperationException("No se pudo generar un identificador de actividad único.");
            activities.Add(new Activity(id, typeId, option.Value, option.Label, !option.Hidden,
                actorId, now, null, null));
            created++;
        }

        return new ActivityReconciliationResult(activities, created, updated);
    }
}
