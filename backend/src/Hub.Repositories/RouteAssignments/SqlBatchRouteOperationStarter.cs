using System.Data;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Fija de forma durable el conjunto de la revisión y serializa reintentos por actor y clave.</summary>
/// <remarks>Este inicio no autoriza ni ejecuta negocios; el procesador debe hacerlo por cada uno.</remarks>
public sealed class SqlBatchRouteOperationStarter(
    HubDbContext db, IRouteAssignmentOperationRepository operations, IRoutePreviewRepository previews) : IBatchRouteOperationStarter
{
    public async Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken cancellationToken)
    {
        if (!BatchRouteOperationPolicy.IsValid(request)) return new("invalid_input", null, []);
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("El inicio requiere un contexto SQL limpio.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var fingerprint = BatchRouteOperationPolicy.Fingerprint(request);
        var existing = await operations.FindForUpdateAsync(request.ActorId, request.IdempotencyKey, cancellationToken);
        if (existing is not null)
        {
            if (!existing.Matches(request.ActorId, request.PreviewId, request.IdempotencyKey, fingerprint))
                return new("idempotency_conflict", null, []);
            await transaction.CommitAsync(cancellationToken);
            return new("ready", existing.Id, existing.Items.Select(x => x.StudentId).ToArray());
        }
        var preview = await previews.FindForUpdateAsync(request.PreviewId, request.ActorId, cancellationToken);
        if (preview is null) return new("review_unavailable", null, []);
        if (preview.IsInvalidated) return new("route_changed", null, []);
        var omissions = preview.Omissions ?? [];
        var students = preview.Businesses.Select(x => x.StudentId).Concat(omissions.Select(x => x.StudentId)).OrderBy(x => x).ToArray();
        if (students.Length == 0 || students.Contains(Guid.Empty) || students.Distinct().Count() != students.Length)
            return new("review_unavailable", null, []);
        var operation = new RouteAssignmentOperation(Guid.NewGuid(), request.PreviewId, request.ActorId,
            request.IdempotencyKey, fingerprint, students);
        foreach (var omission in omissions)
            operation.RecordResult(omission.StudentId,
                BatchRouteOperationPolicy.OmissionStatus(omission.Code),
                omission.Code, "No se pudo incluir el negocio en la revisión.");
        await operations.StageAsync(operation, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new("ready", operation.Id, students);
    }
}
