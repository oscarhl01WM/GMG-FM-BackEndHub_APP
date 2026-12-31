using System.Text.Json.Serialization;

namespace Hub.Business.DirectActivityAssignments;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectReviewInput(IReadOnlyList<Guid> StudentIds, IReadOnlyList<Guid> ActivityIds);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectSingleReviewInput(IReadOnlyList<Guid> ActivityIds);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectActivitySelection(Guid ActivityId, string ExpectedCatalogVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectSingleConfirmationInput(IReadOnlyList<DirectActivitySelection> Activities, string ExpectedReviewVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectBusinessConfirmationInput(Guid StudentId, string ExpectedReviewVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DirectBatchConfirmationInput(IReadOnlyList<DirectActivitySelection> Activities,
    IReadOnlyList<DirectBusinessConfirmationInput> Businesses);

public sealed record DirectCatalogItem(Guid ActivityId, string Name, Guid TypeId, string TypeName, string? PresentationLabel);
public sealed record DirectCandidateIdsView(IReadOnlyList<Guid> StudentIds);
public sealed record DirectCatalogPage(IReadOnlyList<DirectCatalogItem> Items, int Page, int PageSize, int TotalCount, string CatalogRevision);
public sealed record DirectReviewedActivity(Guid ActivityId, int Position, string Name, string TypeName, string? PresentationLabel, string CatalogVersion);
public sealed record DirectCurrentRoute(Guid RouteAssignmentId, Guid RouteVersionId, int VersionNumber, string Version, string Name);
public sealed record DirectProposedUnit(Guid UnitId, string Kind, string Name);
public sealed record DirectProposedActivity(Guid ActivityId, int Position, string Disposition, Guid? AssignmentId,
    string Relation, DirectProposedUnit? Unit);
public sealed record DirectBusinessReview(Guid StudentId, string? DisplayName, bool Eligible, string? Code,
    string? ReviewVersion, DirectCurrentRoute? CurrentRoute, IReadOnlyList<DirectProposedActivity> Activities);
public sealed record DirectCacheNotice(bool StaleAfterFailure, DateTimeOffset? OldestAffectedAtUtc);
public sealed record DirectReviewView(IReadOnlyList<DirectReviewedActivity> Activities,
    IReadOnlyList<DirectBusinessReview> Businesses, DirectCacheNotice? CacheNotice);
public sealed record DirectActivityEffect(Guid ActivityId, Guid AssignmentId, int Position, string Effect, string Relation,
    Guid? RouteAssignmentId, Guid? UnitId, string? UnitKind);
public sealed record DirectConfirmationResult(Guid StudentId, string Status, string? Code, string Message, IReadOnlyList<DirectActivityEffect> Activities);
public sealed record DirectBatchConfirmationResult(IReadOnlyList<DirectConfirmationResult> Items, bool Stopped, string? StopCode, string Message);
public sealed record DirectAssignmentError(string Code, string Message, string? Outcome = null);

/// <summary>La clasificación proviene de evidencia del servidor, nunca de una entrada del navegador.</summary>
public enum DirectFailureScope { Business, Catalog, Shared, Session }

/// <summary>La incertidumbre del commit prevalece sobre el origen de la falla.</summary>
public sealed class DirectAssignmentException : Exception
{
    public DirectAssignmentException(string code, DirectFailureScope scope = DirectFailureScope.Business,
        bool outcomeUnknown = false, bool mutationStarted = false) : base("No fue posible completar la asignación.")
    {
        Code = outcomeUnknown ? "outcome_unknown" : code;
        Scope = scope;
        OutcomeUnknown = outcomeUnknown;
        MutationStarted = mutationStarted;
    }
    public string Code { get; }
    public DirectFailureScope Scope { get; }
    public bool OutcomeUnknown { get; }
    public bool MutationStarted { get; }
    public string Outcome => OutcomeUnknown ? "unknown" : "not_applied";
    public bool StopsBatch => OutcomeUnknown || Scope != DirectFailureScope.Business;
}

/// <summary>Valida toda la forma antes de abrir la primera transacción; conserva el orden visible.</summary>
public static class DirectAssignmentInput
{
    public static void RequireIds(IReadOnlyList<Guid>? values)
    {
        if (values is null || values.Count == 0 || values.Contains(Guid.Empty) || values.Distinct().Count() != values.Count)
            throw new DirectAssignmentException("invalid_input");
    }
    public static void RequireConfirmation(DirectSingleConfirmationInput? input)
    {
        if (input is null || string.IsNullOrWhiteSpace(input.ExpectedReviewVersion) || input.Activities is null ||
            input.Activities.Any(x => x is null || string.IsNullOrWhiteSpace(x.ExpectedCatalogVersion)))
            throw new DirectAssignmentException("invalid_input");
        RequireIds(input.Activities.Select(x => x.ActivityId).ToArray());
    }
    public static void RequireBatch(DirectBatchConfirmationInput? input)
    {
        if (input?.Businesses is null || input.Businesses.Any(x => x is null || string.IsNullOrWhiteSpace(x.ExpectedReviewVersion)))
            throw new DirectAssignmentException("invalid_input");
        RequireIds(input.Businesses.Select(x => x.StudentId).ToArray());
        RequireConfirmation(new(input.Activities, input.Businesses[0].ExpectedReviewVersion));
    }
}
