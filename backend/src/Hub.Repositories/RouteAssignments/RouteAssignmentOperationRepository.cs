using System.Security.Cryptography;
using System.Text;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Serializa actor y clave, incluso antes de que exista la primera operación.</summary>
public sealed class RouteAssignmentOperationRepository(HubDbContext db) : IRouteAssignmentOperationRepository
{
    private readonly HashSet<(Guid TransactionId, Guid ActorId, string Hash)> heldLocks = [];

    public async Task<RouteAssignmentOperation?> FindForUpdateAsync(Guid actorId, string key, CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Actor o clave inválidos.");
        var txId = RequireTransaction();
        var hash = HashKey(key);
        var hex = Convert.ToHexString(hash);
        var resource = $"RUT03:operation:{actorId:D}:{hex}";
        // La transacción conserva el bloqueo hasta commit o rollback. Una colisión comparte bloqueo, no identidad.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=-1;
            IF @result < 0 THROW 51000, 'No se obtuvo el bloqueo de operacion.', 1;
            """, cancellationToken);
        heldLocks.Add((txId, actorId, hex));
        var matches = await db.RouteAssignmentOperations.AsNoTracking()
            .Where(x => x.ActorId == actorId && x.KeyHash == hash).ToListAsync(cancellationToken);
        var exact = matches.Where(x => string.Equals(x.IdempotencyKey, key, StringComparison.Ordinal)).ToArray();
        if (exact.Length > 1) throw new InvalidOperationException("Hay operaciones duplicadas para la clave.");
        if (exact.Length == 0) return null;
        return await ReadOperationAsync(exact[0], cancellationToken);
    }

    public async Task<RouteAssignmentOperation?> FindByIdForUpdateAsync(Guid actorId, Guid operationId,
        CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Identidad de operación inválida.");
        _ = RequireTransaction();
        // La lectura solo obtiene la clave para bloquearla; el resultado se vuelve a leer bajo el bloqueo.
        // Evita conservar un bloqueo compartido antes del bloqueo de aplicación en transacciones serializables.
        var identity = await db.RouteAssignmentOperations.FromSqlInterpolated($"""
            SELECT * FROM [ROUTE_ASSIGNMENT_OPERATION] WITH (READUNCOMMITTED)
            WHERE [Id] = {operationId} AND [ActorId] = {actorId}
            """).AsNoTracking().Select(x => new { x.Id, x.IdempotencyKey }).SingleOrDefaultAsync(cancellationToken);
        if (identity is null) return null;
        var result = await FindForUpdateAsync(actorId, identity.IdempotencyKey, cancellationToken);
        if (result is null || result.Id != identity.Id)
            throw new InvalidOperationException("La identidad de la operación cambió.");
        return result;
    }

    public async Task StageAsync(RouteAssignmentOperation operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var txId = RequireTransaction();
        var hash = HashKey(operation.IdempotencyKey);
        if (!heldLocks.Contains((txId, operation.ActorId, Convert.ToHexString(hash))))
            throw new InvalidOperationException("La clave debe bloquearse en la transacción actual.");

        var matches = await db.RouteAssignmentOperations.AsNoTracking()
            .Where(x => x.ActorId == operation.ActorId && x.KeyHash == hash).ToListAsync(cancellationToken);
        var exact = matches.Where(x => string.Equals(x.IdempotencyKey, operation.IdempotencyKey, StringComparison.Ordinal)).ToArray();
        if (exact.Length > 1 || (exact.Length == 1 && exact[0].Id != operation.Id))
            throw new InvalidOperationException("La clave ya pertenece a otra operación.");
        var previous = exact.SingleOrDefault();
        if (previous is not null && (previous.PreviewId != operation.PreviewId ||
            !string.Equals(previous.RequestFingerprint, operation.RequestFingerprint, StringComparison.Ordinal)))
            throw new InvalidOperationException("La clave ya está asociada a otro contenido.");

        var preview = await db.RoutePreviews.FromSqlInterpolated($"""
            SELECT * FROM [ROUTE_ASSIGNMENT_PREVIEW] WITH (UPDLOCK, HOLDLOCK)
            WHERE [Id] = {operation.PreviewId} AND [ActorId] = {operation.ActorId}
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (preview is null || (preview.IsInvalidated && previous is null))
            throw new InvalidOperationException("La revisión no está disponible.");
        var studentIds = await db.RoutePreviewBusinesses.AsNoTracking().Where(x => x.PreviewId == operation.PreviewId)
            .Select(x => x.StudentId).ToListAsync(cancellationToken);
        if (studentIds.Count == 0 || !studentIds.ToHashSet().SetEquals(operation.Items.Select(x => x.StudentId)))
            throw new InvalidOperationException("Los negocios no coinciden con la revisión.");

        if (previous is null)
        {
            db.RouteAssignmentOperations.Add(new RouteAssignmentOperationRow
            {
                Id = operation.Id, PreviewId = operation.PreviewId, ActorId = operation.ActorId,
                KeyHash = hash, IdempotencyKey = operation.IdempotencyKey,
                RequestFingerprint = operation.RequestFingerprint, Status = (int)operation.Status
            });
            db.RouteAssignmentOperationItems.AddRange(operation.Items.Select(x => new RouteAssignmentOperationItemRow
            {
                OperationId = operation.Id, PreviewId = operation.PreviewId, StudentId = x.StudentId,
                Status = (int)x.Status, Code = x.Code, Message = x.Message
            }));
            return;
        }

        var row = await db.RouteAssignmentOperations.SingleAsync(x => x.Id == operation.Id, cancellationToken);
        var items = await db.RouteAssignmentOperationItems.Where(x => x.OperationId == operation.Id)
            .ToDictionaryAsync(x => x.StudentId, cancellationToken);
        if (items.Count != operation.Items.Count) throw new InvalidOperationException("La operación guardada es inconsistente.");
        foreach (var item in operation.Items)
        {
            if (!items.TryGetValue(item.StudentId, out var stored) || stored.PreviewId != operation.PreviewId)
                throw new InvalidOperationException("El resultado no pertenece a la revisión.");
            if (preview.IsInvalidated && stored.Status == (int)RouteAssignmentOperationItemStatus.Pending &&
                item.Status == RouteAssignmentOperationItemStatus.Applied)
                throw new InvalidOperationException("Una revisión invalidada no admite nuevas aplicaciones.");
            if (stored.Status != (int)RouteAssignmentOperationItemStatus.Pending &&
                (stored.Status != (int)item.Status || !string.Equals(stored.Code, item.Code, StringComparison.Ordinal) ||
                 !string.Equals(stored.Message, item.Message, StringComparison.Ordinal)))
                throw new InvalidOperationException("Un resultado final no puede modificarse.");
            stored.Status = (int)item.Status;
            stored.Code = item.Code;
            stored.Message = item.Message;
        }
        row.Status = (int)operation.Status;
    }

    private async Task<RouteAssignmentOperation> ReadOperationAsync(RouteAssignmentOperationRow row, CancellationToken token)
    {
        var items = await db.RouteAssignmentOperationItems.AsNoTracking().Where(x => x.OperationId == row.Id)
            .OrderBy(x => x.StudentId).ToListAsync(token);
        if (items.Count == 0 || items.Any(x => x.PreviewId != row.PreviewId ||
            !Enum.IsDefined(typeof(RouteAssignmentOperationItemStatus), x.Status)))
            throw new InvalidOperationException("La operación guardada es inconsistente.");
        var operation = new RouteAssignmentOperation(row.Id, row.PreviewId, row.ActorId, row.IdempotencyKey,
            row.RequestFingerprint, items.Select(x => x.StudentId).ToArray());
        foreach (var item in items.Where(x => x.Status != (int)RouteAssignmentOperationItemStatus.Pending))
            operation.RecordResult(item.StudentId, (RouteAssignmentOperationItemStatus)item.Status,
                item.Code ?? throw new InvalidOperationException("Falta el código de resultado."),
                item.Message ?? throw new InvalidOperationException("Falta el mensaje de resultado."));
        if ((int)operation.Status != row.Status) throw new InvalidOperationException("El estado de la operación es inconsistente.");
        return operation;
    }

    private Guid RequireTransaction()
    {
        if (!db.Database.IsSqlServer()) throw new InvalidOperationException("Se requiere SQL Server.");
        return db.Database.CurrentTransaction?.TransactionId
            ?? throw new InvalidOperationException("Se requiere una transacción.");
    }

    private static byte[] HashKey(string key) => SHA256.HashData(Encoding.Unicode.GetBytes(key));
}
