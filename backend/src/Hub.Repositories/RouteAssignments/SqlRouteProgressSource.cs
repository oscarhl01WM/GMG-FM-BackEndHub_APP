using System.Data;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Lee una instantánea coherente de rutas y resultados para negocios autorizados.</summary>
public sealed class SqlRouteProgressSource(HubDbContext db, BusinessAuthorizationService authorization,
    IActivityResultSessionValidator sessions, ISyncCapabilityStateReader capability, ISyncEvidenceReader evidence)
    : IRouteProgressSource, IRouteProgressSnapshotSource
{
    /// <summary>La indisponibilidad de datos o de la guardia nunca se interpreta como ausencia de resultados.</summary>
    public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId,
        IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken) =>
        ReadCoreAsync(actorId, studentIds, false, cancellationToken);

    public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadForSnapshotAsync(Guid actorId,
        IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken) =>
        ReadCoreAsync(actorId, studentIds, true, cancellationToken);

    private async Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadCoreAsync(Guid actorId,
        IReadOnlyCollection<Guid> studentIds, bool inSnapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(studentIds);
        var ids = studentIds.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return new Dictionary<Guid, RouteProgressSummary>();
        if (actorId == Guid.Empty) throw new UnauthorizedAccessException();
        if (inSnapshot)
        {
            var current = db.Database.CurrentTransaction;
            if (!db.Database.IsSqlServer() || current is null ||
                current.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
                throw new InvalidOperationException("La captura de avance requiere una transacción SQL serializable.");
        }
        else if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null) return Unavailable(ids);

        var authorizationVerified = false;
        try
        {
            // El bloqueo por negocio coordina la lectura con los escritores existentes sin exigir SNAPSHOT en el ambiente.
            await using var transaction = inSnapshot ? null :
                await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
            var actorExists = await SqlRouteAuthorizationLocks.AcquireAsync(db, actorId, [], cancellationToken);
            if (!actorExists || !await sessions.IsValidAsync(actorId, cancellationToken)) throw new UnauthorizedAccessException();
            var decisions = await authorization.EvaluateReadBatchForTransactionAsync(ids.Select(id =>
                new BusinessAuthorizationContext(actorId, ProtectedBusinessAction.Read, id,
                    BusinessLifecycleState.Unknown, null, null, "Student")).ToArray(), cancellationToken);
            if (decisions.Count != ids.Length || decisions.Any(result => !result.Decision.Allowed))
                throw new UnauthorizedAccessException();
            authorizationVerified = true;

            var present = new HashSet<Guid>();
            foreach (var id in ids.OrderBy(id => id))
            {
                var student = await db.Students.FromSqlInterpolated(
                    $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                    .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
                if (student is not null) present.Add(id);
            }

            var routes = await db.RouteAssignments.AsNoTracking()
                .Where(route => ids.Contains(route.StudentId) && route.Status == (int)RouteAssignmentStatus.Active)
                .ToArrayAsync(cancellationToken);
            var versionIds = routes.Select(route => route.RouteVersionId).Distinct().ToArray();
            var routeIds = routes.Select(route => route.Id).ToArray();
            var routeVersions = await db.RouteVersions.AsNoTracking().Where(version => versionIds.Contains(version.Id))
                .ToDictionaryAsync(version => version.Id, version => new { version.Name, version.VersionNumber }, cancellationToken);
            var concrete = await db.RouteVersionActivities.AsNoTracking().Where(unit => versionIds.Contains(unit.RouteVersionId))
                .Select(unit => new { unit.Id, unit.RouteVersionId, unit.ActivityId }).ToArrayAsync(cancellationToken);
            var requirements = await db.RouteVersionRequirements.AsNoTracking().Where(unit => versionIds.Contains(unit.RouteVersionId))
                .Select(unit => new { unit.Id, unit.RouteVersionId, unit.ActivityTypeId }).ToArrayAsync(cancellationToken);
            var links = await db.RouteUnitLinks.AsNoTracking().Where(link => routeIds.Contains(link.RouteAssignmentId))
                .ToArrayAsync(cancellationToken);
            var assignmentIds = links.Select(link => link.ActivityAssignmentId).Distinct().ToArray();
            var assignments = await db.ActivityAssignments.AsNoTracking().Where(item => assignmentIds.Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, cancellationToken);
            var results = await db.ActivityResults.AsNoTracking().Where(item => assignmentIds.Contains(item.AssignmentId))
                .ToDictionaryAsync(item => item.AssignmentId, cancellationToken);

            var evaluations = new Dictionary<Guid, RouteUnitResult?>();
            if (assignmentIds.Length > 0)
            {
                var state = await capability.ReadLockedAsync(cancellationToken);
                var guardAvailable = state is SyncCapabilityState.ClosedWithoutConfirmations or
                    SyncCapabilityState.SendingEnabled or SyncCapabilityState.ConfirmationsImported;
                foreach (var id in assignmentIds.OrderBy(id => id))
                {
                    if (!guardAvailable || !assignments.TryGetValue(id, out var assignment))
                    {
                        evaluations[id] = null;
                        continue;
                    }
                    results.TryGetValue(id, out var result);
                    var confirmation = await evidence.ReadAsync(id, cancellationToken);
                    evaluations[id] = confirmation.Status == SyncEvidenceStatus.Unavailable ||
                        (result is null && (confirmation.Status == SyncEvidenceStatus.Confirmed || confirmation.HasTemporaryProtection))
                        ? null : RouteResultProjection.Project(assignment.CriterionSnapshot, assignment.TemplateSnapshot,
                            result is not null, result?.Values);
                }
            }

            var output = new Dictionary<Guid, RouteProgressSummary>();
            foreach (var studentId in ids)
            {
                if (!present.Contains(studentId))
                {
                    output[studentId] = Missing();
                    continue;
                }
                var studentRoutes = routes.Where(route => route.StudentId == studentId).ToArray();
                if (studentRoutes.Length == 0)
                {
                    output[studentId] = RouteProgressCalculator.Calculate(new("no_route", [])) with
                    { CurrentRoute = new("no_route", null) };
                    continue;
                }
                if (studentRoutes.Length != 1)
                {
                    output[studentId] = Missing();
                    continue;
                }
                var route = studentRoutes[0];
                var currentRoute = routeVersions.TryGetValue(route.RouteVersionId, out var routeVersion) &&
                    !string.IsNullOrWhiteSpace(routeVersion.Name) && routeVersion.VersionNumber > 0
                    ? new CurrentRouteValue("available", routeVersion.Name.Trim(), route.RouteVersionId, routeVersion.VersionNumber)
                    : new CurrentRouteValue("unavailable", null);
                var routeConcrete = concrete.Where(unit => unit.RouteVersionId == route.RouteVersionId).ToArray();
                var definitions = routeConcrete.Select(unit => new RouteProgressUnitDefinition(unit.Id, unit.ActivityId, null))
                    .Concat(requirements.Where(unit => unit.RouteVersionId == route.RouteVersionId)
                        .Select(unit => new RouteProgressUnitDefinition(unit.Id, null, unit.ActivityTypeId))).ToArray();
                if (routeConcrete.Select(unit => unit.ActivityId).Distinct().Count() != routeConcrete.Length)
                {
                    output[studentId] = Missing() with { CurrentRoute = currentRoute };
                    continue;
                }
                var routeLinks = new List<RouteProgressLink>();
                foreach (var link in links.Where(link => link.RouteAssignmentId == route.Id))
                {
                    if (link.StudentId != studentId || link.RouteVersionId != route.RouteVersionId ||
                        link.ConcreteUnitId.HasValue == link.RequirementUnitId.HasValue ||
                        !assignments.TryGetValue(link.ActivityAssignmentId, out var assignment) ||
                        assignment.StudentId != studentId || assignment.ActivityId != link.ActivityId || assignment.TypeId != link.TypeId)
                    {
                        routeLinks.Add(new(Guid.Empty, Guid.Empty, Guid.Empty, Guid.Empty, false, null));
                        continue;
                    }
                    routeLinks.Add(new(link.ConcreteUnitId ?? link.RequirementUnitId!.Value, assignment.Id,
                        assignment.ActivityId, assignment.TypeId, assignment.Status == (int)ActivityAssignmentStatus.Active,
                        evaluations.GetValueOrDefault(assignment.Id)));
                }
                output[studentId] = RouteProgressCalculator.Calculate(RouteProgressAssembler.Build(definitions, routeLinks)) with
                { CurrentRoute = currentRoute };
            }
            authorizationVerified = false;
            if (!await sessions.IsValidAsync(actorId, cancellationToken)) throw new UnauthorizedAccessException();
            authorizationVerified = true;
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            return output;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch (Exception exception)
        {
            if (!authorizationVerified) throw new UnauthorizedAccessException("No se pudo verificar el acceso a los indicadores.", exception);
            // La exportación no debe convertir un error de lectura en un archivo parcial.
            if (inSnapshot) throw;
            // No convertir una falla de transacción, guardia o lectura en ausencia de datos.
            return Unavailable(ids);
        }
    }

    private static RouteProgressSummary Missing() => RouteProgressCalculator.Calculate(new("unavailable", [])) with
    { CurrentRoute = new("unavailable", null) };
    private static IReadOnlyDictionary<Guid, RouteProgressSummary> Unavailable(IEnumerable<Guid> ids) =>
        ids.ToDictionary(id => id, _ => Missing());
}
