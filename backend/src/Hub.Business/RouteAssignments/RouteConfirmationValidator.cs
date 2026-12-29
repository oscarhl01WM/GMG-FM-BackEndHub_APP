namespace Hub.Business.RouteAssignments;

/// <summary>Datos autoritativos releídos por el futuro caso de uso de confirmación.</summary>
public sealed record RouteConfirmationValidationInput(Guid ActorId, RoutePreviewDraft Reviewed, RoutePreviewDraft Current,
    bool? IsAuthorized, Guid? CurrentRouteVersionId, bool ConfirmReplacement);

public sealed record RouteConfirmationValidationResult(string Code);

/// <summary>Compara una revisión con fuentes releídas; no bloquea ni persiste datos.</summary>
/// <remarks>La autorización y relectura se deben realizar bajo el protocolo real antes de aplicar la decisión.</remarks>
public sealed class RouteConfirmationValidator
{
    public RouteConfirmationValidationResult Validate(RouteConfirmationValidationInput input)
    {
        if (input is null || !IsComplete(input.Reviewed)) return new("review_unavailable");
        if (input.ActorId == Guid.Empty || input.ActorId != input.Reviewed.ActorId) return new("permission_denied");
        if (input.IsAuthorized is null) return new("authorization_unavailable");
        if (input.IsAuthorized != true) return new("permission_denied");
        if (!IsComplete(input.Current) || input.Current.ActorId != input.Reviewed.ActorId ||
            input.Current.StudentId != input.Reviewed.StudentId || input.Current.RouteVersionId != input.Reviewed.RouteVersionId ||
            input.CurrentRouteVersionId == Guid.Empty)
            return new("review_unavailable");
        if (!string.Equals(input.Reviewed.RouteRevision, input.Current.RouteRevision, StringComparison.Ordinal)) return new("route_changed");
        if (!string.Equals(input.Reviewed.BusinessRevision, input.Current.BusinessRevision, StringComparison.Ordinal) ||
            !string.Equals(input.Reviewed.AssignmentsRevision, input.Current.AssignmentsRevision, StringComparison.Ordinal))
            return new("business_changed");
        if (input.Reviewed.HasReviewedRoute && (!input.Current.HasReviewedRoute ||
            input.Reviewed.ReviewedRouteAssignmentId != input.Current.ReviewedRouteAssignmentId ||
            !string.Equals(input.Reviewed.ReviewedRouteAssignmentRevision, input.Current.ReviewedRouteAssignmentRevision, StringComparison.Ordinal)))
            return new("business_changed");
        if (!SameRevisions(input.Reviewed.CatalogRevisions, input.Current.CatalogRevisions)) return new("catalog_changed");
        if (!input.Reviewed.ExcludedActivityIds.ToHashSet().SetEquals(input.Current.ExcludedActivityIds)) return new("review_changed");
        if (!input.Reviewed.Match.ApprovalRevisions.Keys.ToHashSet().SetEquals(input.Current.Match.ApprovalRevisions.Keys) ||
            !input.Reviewed.Match.Units.SequenceEqual(input.Current.Match.Units)) return new("business_changed");
        if (input.CurrentRouteVersionId == input.Reviewed.RouteVersionId) return new("already_assigned");
        if (input.CurrentRouteVersionId is not null && !input.ConfirmReplacement) return new("replacement_not_confirmed");
        return new("ready");
    }

    private static bool IsComplete(RoutePreviewDraft? value) => value is not null && value.ActorId != Guid.Empty &&
        value.StudentId != Guid.Empty && value.RouteVersionId != Guid.Empty &&
        !string.IsNullOrWhiteSpace(value.RouteRevision) && !string.IsNullOrWhiteSpace(value.BusinessRevision) &&
        !string.IsNullOrWhiteSpace(value.AssignmentsRevision) && value.CatalogRevisions is not null &&
        value.CatalogRevisions.All(x => x.Key != Guid.Empty && !string.IsNullOrWhiteSpace(x.Value)) &&
        value.Match is not null && value.Match.Units is not null && value.Match.Units.Count > 0 &&
        value.Match.Units.All(x => x is not null && x.UnitId != Guid.Empty && x.Position > 0 &&
            Enum.IsDefined(x.Kind) && Enum.IsDefined(x.Disposition)) &&
        value.Match.Units.Select(x => (x.Kind, x.UnitId)).Distinct().Count() == value.Match.Units.Count &&
        value.Match.ApprovalRevisions is not null &&
        value.Match.ApprovalRevisions.All(x => x.Key != Guid.Empty && !string.IsNullOrWhiteSpace(x.Value)) &&
        value.ExcludedActivityIds is not null && !value.ExcludedActivityIds.Contains(Guid.Empty);

    private static bool SameRevisions(IReadOnlyDictionary<Guid, string> left, IReadOnlyDictionary<Guid, string> right) =>
        left.Count == right.Count && left.All(x => right.TryGetValue(x.Key, out var revision) &&
            string.Equals(x.Value, revision, StringComparison.Ordinal));
}
