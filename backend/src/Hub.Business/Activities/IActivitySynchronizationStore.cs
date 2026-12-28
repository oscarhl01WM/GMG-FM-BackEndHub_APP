namespace Hub.Business.Activities;

/// <summary>Resultado de aplicar una respuesta contra la generación vigente del tipo.</summary>
public enum ActivitySynchronizationApplyResult { Updated, Unchanged, Obsolete, Invalid, Conflict, TypeChanged }

/// <summary>Coordina la reserva y la aplicación atómica sin mantener transacciones durante la consulta remota.</summary>
public interface IActivitySynchronizationStore
{
    Task<long> ReserveGenerationAsync(Guid typeId, CancellationToken cancellationToken);

    Task<ActivitySynchronizationApplyResult> ApplyWithCriterionAsync(Guid typeId, long generation, string expectedCriteria,
        IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken cancellationToken);

    Task<ActivitySynchronizationApplyResult> ApplyAsync(Guid typeId, long generation,
        IReadOnlyList<ActivitySourceOption> options, Guid actorId, CancellationToken cancellationToken);
}
