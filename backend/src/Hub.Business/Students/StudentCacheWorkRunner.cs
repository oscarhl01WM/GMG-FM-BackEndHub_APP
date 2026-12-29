using Hub.Models.Students;

namespace Hub.Business.Students;

/// <summary>Ejecuta un trabajo durable usando solo dependencias de la API.</summary>
public sealed class StudentCacheWorkRunner(
    IStudentCacheRepository repository, IStudentDirectoryRepository students, StudentCacheRefreshEngine engine,
    IStudentCrmOwnerReader owners, TimeProvider clock, int batchSize)
{
    public async Task<bool> RunAsync(StudentCacheRefreshRequest work, StudentCacheLeaseToken lease, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(lease);
        if (batchSize is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (work.State != StudentCacheWorkState.Running || work.LeaseGeneration != lease.Generation) return false;
        cancellationToken.ThrowIfCancellationRequested();
        var completedTargets = false;
        var hadError = false;
        try
        {
            if (work.Kind is "sweep" or "student")
            {
                IReadOnlyList<StudentReference> targets;
                if (work.Kind == "sweep") targets = await students.ListAsync(cancellationToken);
                else if (Guid.TryParseExact(work.DeduplicationKey, "D", out var id) && id != Guid.Empty)
                {
                    var target = await students.FindAsync(id, cancellationToken);
                    if (work.LastProcessedTargetId == id) targets = [];
                    else if (target is not null && await AlreadySatisfiedAsync(target, work.RequestedAtUtc, cancellationToken))
                    {
                        if (!await repository.RecordWorkTargetAsync(work.Id, id, true, lease.HolderId, lease.Generation, cancellationToken))
                            throw new InvalidOperationException("Se perdió la coordinación del trabajo.");
                        work.RecordSuccess();
                        targets = [];
                    }
                    else targets = target is null ? [] : [target];
                }
                else throw new InvalidOperationException("Trabajo inválido.");
                if (work.Kind == "sweep" && work.LastProcessedTargetId is { } lastTarget)
                {
                    var cursor = -1;
                    for (var index = 0; index < targets.Count; index++)
                        if (targets[index].Id == lastTarget) { cursor = index; break; }
                    if (cursor < 0) throw new InvalidOperationException("No se pudo recuperar el avance del barrido.");
                    targets = targets.Skip(cursor + 1).ToArray();
                }
                foreach (var batch in targets.Chunk(batchSize))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = await engine.RefreshAsync(batch, lease, cancellationToken, workId: work.Id);
                    if (result.Processed != result.Succeeded + result.Failed || result.Processed != batch.Length)
                        throw new InvalidOperationException("Resultado inválido.");
                    for (var i = 0; i < result.Succeeded; i++) work.RecordSuccess();
                    for (var i = 0; i < result.Failed; i++) work.RecordFailure();
                }
                completedTargets = true;
            }
            else if (work.Kind == "owner-lookup" && Guid.TryParseExact(work.DeduplicationKey, "D", out var accountId) && accountId != Guid.Empty)
            {
                if (work.LastProcessedTargetId == accountId)
                {
                    completedTargets = true;
                }
                else
                {
                var target = await repository.FindOwnerLookupTargetAsync(accountId, cancellationToken);
                if (target is null)
                {
                    if (!await repository.RecordWorkTargetAsync(work.Id, accountId, false, lease.HolderId, lease.Generation, cancellationToken))
                        throw new InvalidOperationException("Se perdió la coordinación del trabajo.");
                    work.RecordFailure();
                }
                else
                {
                    try
                    {
                        var result = await owners.FindCacheOwnerByEmailAsync(target.Email, cancellationToken);
                        var published = await repository.PublishOwnerLookupAsync(target, result, lease.HolderId, lease.Generation, cancellationToken, work.Id);
                        if (!published && !await repository.RecordWorkTargetAsync(work.Id, accountId, false, lease.HolderId, lease.Generation, cancellationToken))
                            throw new InvalidOperationException("Se perdió la coordinación del trabajo.");
                        if (published) work.RecordSuccess();
                        else work.RecordFailure();
                    }
                    catch (InvalidOperationException error)
                    {
                        var recorded = await repository.PublishOwnerLookupFailureAsync(target, StudentCrmFailure.Category(error), TimeSpan.FromMinutes(2),
                            lease.HolderId, lease.Generation, cancellationToken, work.Id);
                        if (!recorded && !await repository.RecordWorkTargetAsync(work.Id, accountId, false, lease.HolderId, lease.Generation, cancellationToken))
                            throw new InvalidOperationException("Se perdió la coordinación del trabajo.");
                        work.RecordFailure();
                    }
                }
                completedTargets = true;
                }
            }
            else throw new InvalidOperationException("Trabajo inválido.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { hadError = true; work.OutcomeCategory = "processing_failed"; }
        cancellationToken.ThrowIfCancellationRequested();
        work.Finish(completedTargets, hadError, clock.GetUtcNow());
        return await repository.CompleteWorkAsync(work, lease.HolderId, lease.Generation, cancellationToken);
    }

    private async Task<bool> AlreadySatisfiedAsync(StudentReference target, DateTimeOffset requestedAtUtc, CancellationToken cancellationToken)
    {
        var profiles = await repository.ReadProfilesAsync([target.Id], cancellationToken);
        if (!profiles.TryGetValue(target.Id, out var profile) || profile.AssociationGeneration != target.AssociationGeneration ||
            !string.Equals(profile.ContactIdAtFetch, target.HubspotContactId, StringComparison.Ordinal) ||
            profile.DealFetchedAtUtc is not { } dealFetched || dealFetched < requestedAtUtc ||
            profile.DealLastFailureAtUtc > dealFetched) return false;
        if (profile.DealState == StudentCacheComponentState.Excluded) return true;
        if (profile.DealState != StudentCacheComponentState.Available || profile.ContactState != StudentCacheComponentState.Available ||
            profile.ContactFetchedAtUtc is not { } contactFetched || contactFetched < requestedAtUtc ||
            profile.ContactLastFailureAtUtc > contactFetched) return false;
        if (string.IsNullOrWhiteSpace(profile.CoordinatorId)) return true;
        var owner = await repository.FindOwnerAsync(profile.CoordinatorId, cancellationToken);
        var now = clock.GetUtcNow();
        return owner is { FetchedAtUtc: not null } &&
            owner.State is StudentCacheComponentState.Available or StudentCacheComponentState.Excluded &&
            !StudentCacheFreshness.NeedsRefresh(owner.FetchedAtUtc, now, TimeSpan.FromHours(8)) &&
            (owner.LastFailureAtUtc is null || owner.LastFailureAtUtc <= owner.FetchedAtUtc);
    }
}
