using System.Text.Json;
using Hub.Business.RouteAssignments;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.RouteAssignments;

/// <summary>Guarda revisiones calculadas por el servidor sin almacenar datos de perfil CRM.</summary>
public sealed class RoutePreviewRepository(HubDbContext db) : IRoutePreviewRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task CreateAsync(Guid previewId, Guid actorId, IReadOnlyCollection<RoutePreviewDraft> drafts,
        DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        if (drafts is null || drafts.Count == 0) throw new ArgumentException("La revisión requiere negocios.", nameof(drafts));
        await CreateWithOmissionsAsync(previewId, actorId, drafts.First().RouteVersionId, drafts, [], createdAtUtc, cancellationToken);
    }

    public async Task CreateWithOmissionsAsync(Guid previewId, Guid actorId, Guid routeVersionId,
        IReadOnlyCollection<RoutePreviewDraft> drafts, IReadOnlyCollection<RoutePreviewOmission> omissions,
        DateTimeOffset createdAtUtc, CancellationToken cancellationToken)
    {
        if (previewId == Guid.Empty || actorId == Guid.Empty || routeVersionId == Guid.Empty || drafts is null || omissions is null ||
            drafts.Count + omissions.Count == 0 ||
            drafts.Any(x => x is null || x.ActorId != actorId || x.StudentId == Guid.Empty || x.RouteVersionId == Guid.Empty) ||
            drafts.Any(x => x.RouteVersionId != routeVersionId) ||
            omissions.Any(x => x is null || x.StudentId == Guid.Empty || string.IsNullOrWhiteSpace(x.Code) || x.Code.Length > 80) ||
            drafts.Select(x => x.StudentId).Concat(omissions.Select(x => x.StudentId)).Distinct().Count() != drafts.Count + omissions.Count)
            throw new ArgumentException("La revisión requiere un actor, una versión y negocios únicos válidos.", nameof(drafts));
        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("El contexto contiene cambios ajenos a la revisión.");

        var frozen = drafts.ToArray();
        var rows = frozen.Select(draft =>
        {
            ValidateDraft(draft, actorId, routeVersionId, draft.StudentId);
            return new RoutePreviewBusinessRow
            {
                PreviewId = previewId, StudentId = draft.StudentId,
                DraftJson = JsonSerializer.Serialize(draft, JsonOptions)
            };
        }).ToArray();
        db.RoutePreviews.Add(new RoutePreviewRow
        {
            Id = previewId, ActorId = actorId, RouteVersionId = routeVersionId, CreatedAtUtc = createdAtUtc.ToUniversalTime()
        });
        db.RoutePreviewBusinesses.AddRange(rows);
        db.RoutePreviewBusinesses.AddRange(omissions.Select(x => new RoutePreviewBusinessRow
        { PreviewId = previewId, StudentId = x.StudentId, DraftJson = "{}", OmissionCode = x.Code }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<StoredRoutePreview?> FindAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken)
    {
        if (previewId == Guid.Empty || actorId == Guid.Empty) throw new ArgumentException("Identidad de revisión inválida.");
        var preview = await db.RoutePreviews.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == previewId && x.ActorId == actorId, cancellationToken);
        if (preview is null) return null;
        var rows = await db.RoutePreviewBusinesses.AsNoTracking().Where(x => x.PreviewId == previewId)
            .OrderBy(x => x.StudentId).ToListAsync(cancellationToken);
        if (rows.Count == 0) throw new InvalidOperationException("La revisión no contiene negocios.");
        var drafts = new List<RoutePreviewDraft>(rows.Count);
        var omissions = new List<RoutePreviewOmission>();
        foreach (var row in rows)
        {
            if (row.OmissionCode is not null)
            {
                if (string.IsNullOrWhiteSpace(row.OmissionCode) || row.OmissionCode.Length > 80)
                    throw new InvalidOperationException("La revisión guardada es inconsistente.");
                omissions.Add(new(row.StudentId, row.OmissionCode));
                continue;
            }
            RoutePreviewDraft draft;
            try { draft = JsonSerializer.Deserialize<RoutePreviewDraft>(row.DraftJson, JsonOptions)
                ?? throw new JsonException("Revisión vacía."); }
            catch (JsonException error) { throw new InvalidOperationException("La revisión guardada no está disponible.", error); }
            ValidateDraft(draft, actorId, preview.RouteVersionId, row.StudentId);
            drafts.Add(draft);
        }
        return new StoredRoutePreview(preview.Id, preview.ActorId, preview.RouteVersionId,
            preview.IsInvalidated, drafts.AsReadOnly(), omissions.AsReadOnly());
    }

    public async Task<StoredRoutePreview?> FindForUpdateAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken)
    {
        if (previewId == Guid.Empty || actorId == Guid.Empty) throw new ArgumentException("Identidad de revisión inválida.");
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Se requiere una transacción SQL Server.");
        var locked = await db.RoutePreviews.FromSqlInterpolated($"""
            SELECT * FROM [ROUTE_ASSIGNMENT_PREVIEW] WITH (UPDLOCK, HOLDLOCK)
            WHERE [Id] = {previewId} AND [ActorId] = {actorId}
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return locked is null ? null : await FindAsync(previewId, actorId, cancellationToken);
    }

    public async Task<bool> InvalidateAsync(Guid previewId, Guid actorId, CancellationToken cancellationToken)
    {
        if (await FindForUpdateAsync(previewId, actorId, cancellationToken) is null) return false;
        await db.RoutePreviews.Where(x => x.Id == previewId && x.ActorId == actorId && !x.IsInvalidated)
            .ExecuteUpdateAsync(update => update.SetProperty(x => x.IsInvalidated, true), cancellationToken);
        return true;
    }

    private static void ValidateDraft(RoutePreviewDraft draft, Guid actorId, Guid versionId, Guid studentId)
    {
        if (draft.ActorId != actorId || draft.StudentId != studentId || draft.RouteVersionId != versionId ||
            string.IsNullOrWhiteSpace(draft.RouteRevision) || string.IsNullOrWhiteSpace(draft.BusinessRevision) ||
            string.IsNullOrWhiteSpace(draft.AssignmentsRevision) || draft.CatalogRevisions is null ||
            draft.CatalogRevisions.Any(x => x.Key == Guid.Empty || string.IsNullOrWhiteSpace(x.Value)) ||
            draft.Match is null || draft.Match.Units is null || draft.Match.Units.Count == 0 ||
            draft.Match.Units.Any(x => x is null || x.UnitId == Guid.Empty || x.Position < 1 ||
                !Enum.IsDefined(x.Kind) || !Enum.IsDefined(x.Disposition)) ||
            draft.Match.Units.Select(x => (x.Kind, x.UnitId)).Distinct().Count() != draft.Match.Units.Count ||
            draft.Match.ApprovalRevisions is null ||
            draft.Match.ApprovalRevisions.Any(x => x.Key == Guid.Empty || string.IsNullOrWhiteSpace(x.Value)) ||
            draft.ExcludedActivityIds is null || draft.ExcludedActivityIds.Contains(Guid.Empty) ||
            draft.ReviewedRouteAssignmentId == Guid.Empty ||
            (draft.HasReviewedRoute && (draft.ReviewedRouteAssignmentId.HasValue != (draft.ReviewedRouteAssignmentRevision is not null))) ||
            (draft.ReviewedRouteAssignmentRevision is not null && string.IsNullOrWhiteSpace(draft.ReviewedRouteAssignmentRevision)))
            throw new InvalidOperationException("La revisión guardada es inconsistente.");
    }
}
