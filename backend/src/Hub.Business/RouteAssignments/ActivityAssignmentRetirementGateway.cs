namespace Hub.Business.RouteAssignments;

/// <summary>Resuelve la asignación y el contexto de negocio antes de delegar un retiro.</summary>
/// <remarks>El ejecutor real y el acceso compartido deben integrarse y validarse antes de registrar este servicio.</remarks>
public sealed class ActivityAssignmentRetirementGateway(
    IActivityRetirementAssignmentLookup assignments,
    IEnumerable<IAssignmentBusinessContextSource> businessSources,
    IEnumerable<IActivityRetirementExecutor> executors)
{
    public async Task<ActivityRetirementResult> RetireAsync(ActivityRetirementRequest? request, CancellationToken cancellationToken)
    {
        if (request is null || request.ActorId == Guid.Empty || request.AssignmentId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > 200 ||
            !ActivityRetirementReason.IsValid(request.Reason))
            return new("invalid_input");
        var sources = businessSources.ToArray();
        if (sources.Length != 1) return new("authorization_unavailable");
        var availableExecutors = executors.ToArray();
        if (availableExecutors.Length != 1) return new("retirement_unavailable");

        Guid? studentId;
        try { studentId = await assignments.FindStudentIdAsync(request.ActorId, request.AssignmentId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new("retirement_unavailable"); }
        if (studentId is null || studentId == Guid.Empty) return new("not_found");

        AssignmentBusinessContext? business;
        try { business = await sources[0].FindCurrentAsync(request.ActorId, studentId.Value, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new("authorization_unavailable"); }
        if (business is null || business.StudentId != studentId || business.OwnerAccountId == Guid.Empty ||
            string.IsNullOrWhiteSpace(business.Revision)) return new("authorization_unavailable");

        try { return await availableExecutors[0].ExecuteAsync(request, business, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return new("retirement_unavailable"); }
    }
}
