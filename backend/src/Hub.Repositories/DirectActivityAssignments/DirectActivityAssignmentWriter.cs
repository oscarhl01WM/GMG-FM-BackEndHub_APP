using System.Data;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.DirectActivityAssignments;

/// <summary>Confirma un negocio con snapshots, vínculos y auditoría atómicos, sin estado de lote ni efectos CRM.</summary>
public sealed class DirectActivityAssignmentWriter(HubDbContext db, DirectActivityAssignmentStateReader states,
    DirectActivityAssignmentLocks locks, DirectActivityAssignmentMutationAuthorizer authorization,
    DirectActivityAssignmentPlanner planner, ActivityAssignmentSnapshotFactory snapshots,
    ITransactionalSecurityEventWriter audit, IClock clock) : IDirectActivityAssignmentWriter
{
    public async Task<DirectConfirmationResult> ConfirmAsync(Guid actorId, Guid studentId, DirectSingleConfirmationInput input, CancellationToken token)
    {
        DirectAssignmentInput.RequireConfirmation(input);
        if (actorId == Guid.Empty || studentId == Guid.Empty) throw new DirectAssignmentException("invalid_input");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is not null || db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("La confirmación requiere un contexto SQL limpio e independiente.");
        try { return await ConfirmCoreAsync(actorId, studentId, input, token); }
        catch (DirectAssignmentException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared); }
        finally { db.ChangeTracker.Clear(); }
    }

    private async Task<DirectConfirmationResult> ConfirmCoreAsync(Guid actorId, Guid studentId, DirectSingleConfirmationInput input, CancellationToken token)
    {
        // Capturar identidad antes de obtener el contexto cacheado; verificarla de nuevo bajo el bloqueo del negocio.
        var preliminary = await states.PreliminaryAsync(studentId, input.Activities.Select(x => x.ActivityId).ToArray(), token);
        var business = await states.FindContextAsync(actorId, studentId, token);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var commitAttempted = false; var changed = false; var finished = false;
        try
        {
            var allowed = await authorization.EvaluateAsync(actorId, business, token);
            if (!allowed.Decision.Allowed)
            {
                authorization.StageDecision(actorId, allowed);
                await db.SaveChangesAsync(token); await transaction.CommitAsync(token); finished = true;
                throw new DirectAssignmentException(DirectActivityAssignmentMutationAuthorizer.DenialCode(allowed.Decision));
            }
            var selected = await locks.AcquireAsync(preliminary, input.Activities, token);
            var state = await states.ReadLockedAsync(allowed.Business, preliminary, token);
            var proposal = planner.Plan(state, selected);
            if (DirectActivityAssignmentReviewService.Version(actorId, state, selected, proposal) != input.ExpectedReviewVersion)
                throw new DirectAssignmentException("business_changed");
            var created = new List<NewActivityAssignment>(); var links = new List<RouteUnitLinkRow>(); var effects = new List<DirectActivityEffect>();
            foreach (var item in proposal)
            {
                var assignmentId = item.AssignmentId;
                if (item.Disposition == "create")
                {
                    var capture = selected.Single(x => x.Detail.Id == item.ActivityId);
                    var assignment = snapshots.Create(Guid.NewGuid(), studentId, actorId, capture.Detail, capture.Detail.Version, clock.UtcNow);
                    assignmentId = assignment.Id; created.Add(new(assignment, capture.Detail.TypeId));
                    if (item.Unit is { } unit && state.CurrentRoute is { } route)
                        links.Add(new RouteUnitLinkRow { Id = Guid.NewGuid(), StudentId = studentId, RouteAssignmentId = route.RouteAssignmentId,
                            RouteVersionId = route.RouteVersionId, ActivityAssignmentId = assignment.Id, ActivityId = item.ActivityId, TypeId = capture.Detail.TypeId,
                            ConcreteUnitId = unit.Kind == "activity" ? unit.UnitId : null, RequirementUnitId = unit.Kind == "requirement" ? unit.UnitId : null });
                    audit.Stage(new SecurityEvent(actorId, SecurityEventAction.ActivityAssignmentCreated, SecurityEventOutcome.Succeeded, clock.UtcNow.ToUniversalTime())
                    { TargetType = "ActivityAssignment", TargetId = assignment.Id.ToString("D"), AuthorizationBasis = allowed.Decision.AuthorizationBasis,
                        Reason = $"Negocio={studentId:D}; actividad={item.ActivityId:D}" });
                }
                effects.Add(new(item.ActivityId, assignmentId!.Value, item.Position, item.Disposition == "create" ? "created" : "already_assigned",
                    item.Relation, item.Unit is null ? null : state.CurrentRoute!.RouteAssignmentId, item.Unit?.UnitId, item.Unit?.Kind));
            }
            changed = created.Count != 0;
            new ActivityAssignmentStaging(db).Stage(created, links);
            if (links.Count != 0)
            {
                var root = await db.RouteAssignments.SingleAsync(x => x.Id == state.CurrentRoute!.RouteAssignmentId, token);
                // Mismo protocolo del vínculo manual: tocar la raíz sin cambiar su estado funcional.
                db.Entry(root).Property(x => x.Status).IsModified = true;
            }
            if (changed) authorization.StageDecision(actorId, allowed);
            await authorization.RevalidateAsync(actorId, allowed, token);
            await db.SaveChangesAsync(token);
            await authorization.RevalidateAsync(actorId, allowed, token);
            commitAttempted = changed;
            await transaction.CommitAsync(token); finished = true;
            return new(studentId, changed ? "applied" : "already_assigned", null,
                changed ? "Actividades asignadas." : "Las actividades ya estaban asignadas; se conservaron sin cambios.", effects);
        }
        catch (Exception error)
        {
            if (!finished)
            {
                try { await transaction.RollbackAsync(CancellationToken.None); }
                catch (Exception) { throw new DirectAssignmentException("outcome_unknown", DirectFailureScope.Shared, true, changed); }
            }
            if (commitAttempted && !finished) throw new DirectAssignmentException("outcome_unknown", DirectFailureScope.Shared, true, changed);
            if (error is DirectAssignmentException known) throw new DirectAssignmentException(known.Code, known.Scope, known.OutcomeUnknown, changed || known.MutationStarted);
            if (error is OperationCanceledException && token.IsCancellationRequested) throw;
            if (error is ActivitySnapshotException snapshot) throw new DirectAssignmentException(snapshot.Code == "route_activity_hidden" ? "activity_hidden" : snapshot.Code, DirectFailureScope.Catalog, false, changed);
            if (error is DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 } })
                throw new DirectAssignmentException("business_changed", DirectFailureScope.Business, false, changed);
            // Un rollback no demuestra aislamiento. Ante falta de evidencia, detener el proveedor compartido.
            throw new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared, false, changed);
        }
    }
}
