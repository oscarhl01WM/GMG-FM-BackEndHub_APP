namespace Hub.Api.ActivityResults;

/// <summary>Datos congelados por la persistencia después de marcar el despacho.</summary>
public sealed record ActivitySendDispatchWork(Guid OperationId, string BusinessCrmId, IReadOnlyList<HubSpotWriteField> Fields);
public interface IActivitySendDispatchStore
{
    /// <summary>Valida y marca el despacho de forma atómica antes de devolver trabajo.</summary>
    Task<ActivitySendDispatchWork?> BeginAsync(Guid operationId, CancellationToken token);
    /// <summary>Conserva el resultado y la evidencia de forma atómica; unknown conserva barreras.</summary>
    Task CompleteAsync(Guid operationId, HubSpotWriteResult result, CancellationToken token);
}

/// <summary>Coordina un despacho sin transacción SQL abierta durante la llamada remota.</summary>
public sealed class ActivitySendProcessor(IActivitySendDispatchStore store, IHubSpotResultWriter writer)
{
    public async Task ProcessAsync(Guid operationId, CancellationToken token)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("La operación es obligatoria.", nameof(operationId));
        var work = await store.BeginAsync(operationId, token);
        if (work is null) return;
        HubSpotWriteResult result;
        try
        {
            if (work.OperationId != operationId || string.IsNullOrWhiteSpace(work.BusinessCrmId) || work.Fields is null || work.Fields.Count == 0)
                result = new(HubSpotWriteStatus.Unknown, []);
            else result = await writer.WriteAsync(work.BusinessCrmId, work.Fields, token);
        }
        catch (Exception) { result = new(HubSpotWriteStatus.Unknown, []); }
        var names = (work.Fields ?? []).Select(field => field.InternalName).ToHashSet(StringComparer.Ordinal);
        if (!Enum.IsDefined(result.Status) || result.ChangedProperties is null || result.Status == HubSpotWriteStatus.Confirmed &&
            (result.ChangedProperties.Count == 0 || result.ChangedProperties.Any(name => !names.Contains(name))))
            result = new(HubSpotWriteStatus.Unknown, []);
        using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await store.CompleteAsync(operationId, result, completion.Token);
    }
}
