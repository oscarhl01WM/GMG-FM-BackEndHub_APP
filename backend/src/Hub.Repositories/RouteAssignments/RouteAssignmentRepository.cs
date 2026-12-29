using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Prepara asignaciones y conserva las anteriores en la transacción SQL existente.</summary>
/// <remarks>Revalida la configuración protegida; la autorización y la auditoría corresponden al llamador.</remarks>
public sealed class RouteAssignmentRepository(HubDbContext db, IRouteVersionLock versionLock) : IRouteAssignmentRepository
{
    public async Task StageAsync(RouteAssignmentWriteSet writeSet, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writeSet);
        var route = writeSet.Route ?? throw new ArgumentException("La ruta es obligatoria.", nameof(writeSet));
        if (writeSet.NewActivities is null || writeSet.Links is null || writeSet.Exclusions is null ||
            string.IsNullOrWhiteSpace(writeSet.ExpectedRouteRevision) || writeSet.ExpectedCatalogRevisions is null ||
            writeSet.ExpectedCatalogRevisions.Any(x => x.Key == Guid.Empty || string.IsNullOrWhiteSpace(x.Value)) ||
            route.Status != RouteAssignmentStatus.Active ||
            writeSet.NewActivities.Any(x => x is null || x.Assignment is null || x.TypeId == Guid.Empty ||
                x.Assignment.StudentId != route.StudentId || x.Assignment.Status != ActivityAssignmentStatus.Active) ||
            writeSet.Links.Any(x => x is null || x.RouteAssignmentId != route.Id) ||
            writeSet.Exclusions.Any(x => x is null || x.RouteAssignmentId != route.Id) ||
            writeSet.NewActivities.GroupBy(x => x.Assignment.ActivityId).Any(x => x.Count() != 1) ||
            writeSet.NewActivities.GroupBy(x => x.Assignment.Id).Any(x => x.Count() != 1) ||
            writeSet.Links.GroupBy(x => (x.UnitKind, x.UnitId)).Any(x => x.Count() != 1) ||
            writeSet.Links.GroupBy(x => x.ActivityAssignmentId).Any(x => x.Count() != 1) ||
            writeSet.Exclusions.GroupBy(x => x.ActivityId).Any(x => x.Count() != 1))
            throw new ArgumentException("La asignación contiene datos inconsistentes.", nameof(writeSet));
        if (!db.Database.IsSqlServer()) throw new InvalidOperationException("Se requiere SQL Server.");
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Se requiere una transacción.");

        var catalog = await SqlRouteCatalogLocks.AcquireAsync(db, versionLock, route.RouteVersionId,
            writeSet.ExpectedRouteRevision, writeSet.ExpectedCatalogRevisions, cancellationToken);
        foreach (var added in writeSet.NewActivities)
        {
            if (!catalog.Activities.TryGetValue(added.Assignment.ActivityId, out var configuration) ||
                configuration.TypeId != added.TypeId ||
                !string.Equals(configuration.CriterionSnapshot, added.Assignment.CriterionSnapshot, StringComparison.Ordinal) ||
                !string.Equals(configuration.TemplateSnapshot, added.Assignment.TemplateSnapshot, StringComparison.Ordinal) ||
                writeSet.Links.Count(x => x.ActivityAssignmentId == added.Assignment.Id && x.UnitKind == RouteLinkKind.Activity) != 1)
                throw new InvalidOperationException("La asignación no coincide con la configuración protegida.");
        }
        var excludedActivityIds = writeSet.Exclusions.Select(x => x.ActivityId).ToHashSet();
        if (catalog.Units.Any(unit => !excludedActivityIds.Contains(unit.ActivityId) &&
            !writeSet.Links.Any(link => link.UnitKind == RouteLinkKind.Activity && link.UnitId == unit.UnitId)))
            throw new InvalidOperationException("Una actividad concreta no está vinculada ni excluida.");

        // Serializa las escrituras que compartan este protocolo para el mismo negocio.
        var student = await db.Students.FromSqlInterpolated(
            $"SELECT * FROM [STUDENT] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {route.StudentId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (student is null) throw new InvalidOperationException("El negocio no existe.");

        var current = await db.RouteAssignments.AsNoTracking().SingleOrDefaultAsync(
            x => x.StudentId == route.StudentId && x.Status == (int)RouteAssignmentStatus.Active, cancellationToken);
        if (current?.Id != writeSet.PreviousRouteAssignmentId)
            throw new InvalidOperationException("La ruta vigente cambió.");
        if (current?.RouteVersionId == route.RouteVersionId)
            throw new InvalidOperationException("La misma versión ya está asignada.");

        var newById = writeSet.NewActivities.ToDictionary(x => x.Assignment.Id);
        var existingIds = writeSet.Links.Select(x => x.ActivityAssignmentId).Where(x => !newById.ContainsKey(x)).ToArray();
        var existing = await db.ActivityAssignments.AsNoTracking()
            .Where(x => existingIds.Contains(x.Id) && x.StudentId == route.StudentId &&
                x.Status == (int)ActivityAssignmentStatus.Active).ToDictionaryAsync(x => x.Id, cancellationToken);
        if (existing.Count != existingIds.Length)
            throw new InvalidOperationException("Una actividad vinculada no está activa para el negocio.");

        var excludedIds = writeSet.Exclusions.Select(x => x.ActivityId).ToHashSet();
        var linkRows = new List<RouteUnitLinkRow>();
        foreach (var link in writeSet.Links)
        {
            var isNew = newById.TryGetValue(link.ActivityAssignmentId, out var added);
            var activityId = isNew ? added!.Assignment.ActivityId : existing[link.ActivityAssignmentId].ActivityId;
            var typeId = isNew ? added!.TypeId : existing[link.ActivityAssignmentId].TypeId;
            if (excludedIds.Contains(activityId))
                throw new ArgumentException("Una actividad excluida no puede vincularse.", nameof(writeSet));
            linkRows.Add(new RouteUnitLinkRow
            {
                Id = Guid.NewGuid(), RouteAssignmentId = route.Id, StudentId = route.StudentId,
                RouteVersionId = route.RouteVersionId, ActivityAssignmentId = link.ActivityAssignmentId,
                ActivityId = activityId, TypeId = typeId,
                ConcreteUnitId = link.UnitKind == RouteLinkKind.Activity ? link.UnitId : null,
                RequirementUnitId = link.UnitKind == RouteLinkKind.Requirement ? link.UnitId : null
            });
        }
        if (current is not null)
        {
            // No ejecuta SaveChanges ni guarda anticipadamente otros objetos del contexto.
            var updated = await db.RouteAssignments.Where(x => x.Id == current.Id && x.Status == (int)RouteAssignmentStatus.Active)
                .ExecuteUpdateAsync(x => x.SetProperty(r => r.Status, (int)RouteAssignmentStatus.Historical), cancellationToken);
            if (updated != 1) throw new InvalidOperationException("La ruta vigente cambió.");
        }

        db.RouteAssignments.Add(new RouteAssignmentRow
        {
            Id = route.Id, StudentId = route.StudentId, RouteVersionId = route.RouteVersionId,
            Status = (int)route.Status, CreatedByUserId = route.CreatedByUserId, CreatedAtUtc = route.CreatedAtUtc
        });
        db.ActivityAssignments.AddRange(writeSet.NewActivities.Select(x => new ActivityAssignmentRow
        {
            Id = x.Assignment.Id, StudentId = x.Assignment.StudentId, ActivityId = x.Assignment.ActivityId,
            TypeId = x.TypeId, Status = (int)x.Assignment.Status, AssignedByUserId = x.Assignment.AssignedByUserId,
            AssignedAtUtc = x.Assignment.AssignedAtUtc, CriterionSnapshot = x.Assignment.CriterionSnapshot,
            TemplateSnapshot = x.Assignment.TemplateSnapshot
        }));
        db.RouteUnitLinks.AddRange(linkRows);
        db.RouteActivityExclusions.AddRange(writeSet.Exclusions.Select(x => new RouteActivityExclusionRow
        {
            RouteAssignmentId = x.RouteAssignmentId, ActivityId = x.ActivityId, ActorId = x.ActorId,
            CreatedAtUtc = x.CreatedAtUtc
        }));
    }
}
