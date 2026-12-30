using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Hub.Repositories.ActivityResults;

/// <summary>Comprueba el origen de la asignación sin utilizar nombres visibles.</summary>
public sealed class ActivitySendPrincipalSourceResolver(HubDbContext db)
{
    public async Task<VerifiedPrincipalMapping?> FindAsync(ActivityAssignmentRow assignment, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (!db.Database.IsSqlServer() || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("La correspondencia requiere una transacción SQL autorizada.");
        var type = await db.ActivityTypes.AsNoTracking().SingleOrDefaultAsync(item => item.Id == assignment.TypeId, token);
        var activity = await db.CatalogActivities.AsNoTracking().SingleOrDefaultAsync(item => item.Id == assignment.ActivityId, token);
        return Validate(assignment, activity, type);
    }

    public static VerifiedPrincipalMapping? Validate(ActivityAssignmentRow assignment, CatalogActivity? activity, ActivityType? type)
    {
        if (assignment is null || assignment.Id == Guid.Empty || activity is null || type is null ||
            assignment.ActivityId != activity.Id || assignment.TypeId != activity.TypeId || activity.TypeId != type.Id ||
            type.PropertyType is not ("select" or "multiSelect") || string.IsNullOrWhiteSpace(type.InternalName) ||
            string.IsNullOrWhiteSpace(activity.SourceValue) ||
            !CatalogActivity.SourceHash(activity.SourceValue).SequenceEqual(activity.SourceValueHash)) return null;
        try
        {
            using var json = JsonDocument.Parse(assignment.TemplateSnapshot);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
            var catalogSource = new VerifiedPrincipalMapping(type.InternalName, type.PropertyType, activity.SourceValue);
            if (!json.RootElement.TryGetProperty("principalSource", out _)) return catalogSource;
            var snapshotSource = SendFieldMapping.ReadPrincipalSource(assignment.TemplateSnapshot);
            return snapshotSource == catalogSource ? snapshotSource : null;
        }
        catch (JsonException) { return null; }
    }
}
