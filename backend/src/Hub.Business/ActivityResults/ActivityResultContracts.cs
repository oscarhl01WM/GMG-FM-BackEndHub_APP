namespace Hub.Business.ActivityResults;

/// <summary>Constantes y reglas del contrato de concurrencia para resultados locales.</summary>
public static class ActivityResultWriteGuards
{
    public const string AbsentVersion = "none";
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static bool IsValidVersion(string? version) => version == AbsentVersion ||
        (Guid.TryParseExact(version, "D", out var token) && token != Guid.Empty);

    public static bool VersionMatches(string? expected, Guid? current)
    {
        if (expected == AbsentVersion) return current is null;
        return Guid.TryParseExact(expected, "D", out var token) && token != Guid.Empty && current == token;
    }

    /// <summary>Compara el documento completo para evitar revisiones sin cambios.</summary>
    public static bool ValuesMatch(ActivityResultValues previous, ActivityResultValues proposed)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(proposed);
        return System.Text.Json.JsonElement.DeepEquals(System.Text.Json.JsonSerializer.SerializeToElement(previous, JsonOptions),
            System.Text.Json.JsonSerializer.SerializeToElement(proposed, JsonOptions));
    }
}

/// <summary>Solicitud interna; el servidor determina evaluación, identidad y evidencia.</summary>
public sealed record ActivityResultWrite(Guid StudentId, Guid AssignmentId, Guid ActorId,
    string Version, ActivityResultValues Values, bool CorrectionConfirmed, bool SkipIfUnchanged = false);
public sealed record ActivityResultSaved(Guid Id, string Version, ActivityResultEvaluation Evaluation,
    ActivityResultValues? Values = null, bool HasConfirmedSync = false, DateTimeOffset? LastConfirmedAt = null, IReadOnlyCollection<Guid>? ProtectedFieldIds = null,
    bool Unchanged = false);

/// <summary>Preparación de cambio dentro de la transacción autorizada del negocio.</summary>
public interface IActivityResultRepository
{
    Task<Guid?> FindStudentIdAsync(Guid assignmentId, CancellationToken cancellationToken);
    Task<ActivityResultSaved> StageAsync(ActivityResultWrite request, CancellationToken cancellationToken);
}

public sealed class ActivityResultWriteException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
public sealed record AssignmentListSource(Guid AssignmentId, Guid StudentId, Guid ActivityId, string ActivityName,
    string TypeName, bool LinkedToRoute, bool Active, string? CriterionState, bool IsComplete);
public sealed record StudentActivityAssignmentItem(Guid AssignmentId, Guid ActivityId, string ActivityName, string TypeName,
    string Source, string Status, bool CanEdit, string? CriterionState, bool IsComplete)
{
    public string? ActivityState { get; init; }
}
public sealed record StudentActivityAssignmentPage(IReadOnlyList<StudentActivityAssignmentItem> Items, int Offset, int Limit, bool HasMore);
public sealed record StudentActivityAssignmentQueryResult(string Code, StudentActivityAssignmentPage? Page = null);

public static class StudentActivityAssignmentProjection
{
    public static StudentActivityAssignmentItem Create(Guid studentId, AssignmentListSource source, bool canEditBusiness)
    {
        if (studentId == Guid.Empty || source.StudentId != studentId || source.AssignmentId == Guid.Empty || source.ActivityId == Guid.Empty)
            throw new InvalidOperationException("La asignación no corresponde al negocio.");
        return new(source.AssignmentId, source.ActivityId, source.ActivityName, source.TypeName,
            source.LinkedToRoute ? "route" : "direct", source.Active ? "active" : "retired",
            source.Active && canEditBusiness, source.CriterionState, source.IsComplete);
    }
}

public interface IStudentActivityAssignmentQuery
{
    Task<StudentActivityAssignmentQueryResult> FindAsync(Guid actorId, Guid studentId, int offset, int limit, CancellationToken cancellationToken);
}
/// <summary>Detalle autorizado basado en el snapshot y la evidencia del servidor.</summary>
public sealed record ActivityResultDetail(Guid AssignmentId, Guid StudentId, Guid ActivityId, string ActivityName,
    Hub.Business.Activities.ActivityCriterion Criterion, Hub.Business.Activities.ActivityTemplateView Template,
    ActivityResultValues Values, ActivityResultEvaluation Evaluation, string Version, bool CanEdit,
    bool HasConfirmedSync, DateTimeOffset? LastConfirmedAt, IReadOnlyCollection<Guid> ProtectedFieldIds)
{
    public bool HasTemporarySendProtection { get; init; }
    public string? TemporarySendState { get; init; }
    public IReadOnlyCollection<Guid> PendingProtectedFieldIds { get; init; } = [];
    public bool CanRequestSend { get; init; }
    public string SyncStatus { get; init; } = "not_requested";
    public string? SendFailureCode { get; init; }
}

/// <summary>Elegibilidad de envío calculada por el servidor dentro de la consulta autorizada.</summary>
public sealed record ActivitySendAvailabilityResult(bool CanRequestSend, string? VerifiedStatus = null, string? FailureCode = null,
    bool ContentAlreadySynced = false);
public interface IActivitySendAvailability
{
    Task<ActivitySendAvailabilityResult> EvaluateAsync(Guid assignmentId, ActivityResultValues values, CancellationToken token);
}
public sealed record ActivitySendOperationView(Guid OperationId, string State, string ResultVersion, string? FailureCode, bool IsRequester);
public sealed record ActivityResultQueryResult(string Code, ActivityResultDetail? Detail = null, ActivityResultEvaluation? Evaluation = null,
    ActivitySendOperationView? Operation = null, bool ContentAlreadySynced = false, Guid? FieldId = null);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record ActivityResultProposal([property: System.Text.Json.Serialization.JsonRequired] string Version, [property: System.Text.Json.Serialization.JsonRequired] ActivityResultValues Values, bool CorrectionConfirmed);

public interface IActivityResultQuery
{
    Task<ActivityResultQueryResult> FindAsync(Guid actorId, Guid assignmentId, CancellationToken cancellationToken);
    Task<ActivityResultQueryResult> EvaluateAsync(Guid actorId, Guid assignmentId, ActivityResultProposal proposal, CancellationToken cancellationToken);
    Task<ActivityResultQueryResult> FindSendOperationAsync(Guid actorId, Guid assignmentId, Guid operationId, CancellationToken cancellationToken) =>
        Task.FromResult(new ActivityResultQueryResult("result_unavailable"));
}
public interface IActivityResultMutationAuthorizer
{
    Task<Hub.Business.RouteAssignments.RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId,
        string version, ActivityResultValues values, bool correctionConfirmed, CancellationToken cancellationToken);
}

/// <summary>Guardado grupal que conserva la revisión cuando el documento no cambia.</summary>
public interface IBulkActivityResultMutationAuthorizer
{
    Task<Hub.Business.RouteAssignments.RouteMutationAuthorizationResult<ActivityResultSaved>> SaveAsync(Guid actorId, Guid assignmentId,
        string version, ActivityResultValues values, bool correctionConfirmed, CancellationToken cancellationToken);
}
