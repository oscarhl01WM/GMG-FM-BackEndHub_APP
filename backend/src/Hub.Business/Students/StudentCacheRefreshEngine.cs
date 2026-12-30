using Hub.Models.Students;

namespace Hub.Business.Students;

public sealed record StudentCacheRefreshCounts(int Processed, int Succeeded, int Failed);

/// <summary>Actualiza un lote acotado y conserva cada componente ante fallos parciales.</summary>
public sealed class StudentCacheRefreshEngine(
    IStudentCacheRepository repository, IStudentCrmBatchReader source, IStudentCrmOwnerReader owners,
    TimeProvider clock, string pipelineId)
{
    public async Task<StudentCacheRefreshCounts> RefreshAsync(IReadOnlyList<StudentReference> targets,
        StudentCacheLeaseToken lease, CancellationToken cancellationToken, bool forceDirect = false, Guid? workId = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(lease);
        if (targets.Count > 100) throw new ArgumentOutOfRangeException(nameof(targets));
        if (string.IsNullOrWhiteSpace(pipelineId)) throw new InvalidOperationException("Falta configurar el pipeline.");
        if (targets.Count == 0) return new(0, 0, 0);
        var oldProfiles = await repository.ReadProfilesAsync(targets.Select(target => target.Id).ToArray(), cancellationToken);
        var nowAtStart = clock.GetUtcNow();
        bool RecentlyFailed(StudentReference target, bool contact)
        {
            if (forceDirect || !oldProfiles.TryGetValue(target.Id, out var prior) ||
                prior.AssociationGeneration != target.AssociationGeneration ||
                !string.Equals(prior.ContactIdAtFetch, target.HubspotContactId, StringComparison.Ordinal)) return false;
            var failure = contact ? prior.ContactLastFailureAtUtc : prior.DealLastFailureAtUtc;
            return failure is { } at && at <= nowAtStart && nowAtStart - at < TimeSpan.FromMinutes(2);
        }
        var contactIds = targets.Where(target => !RecentlyFailed(target, true)).Select(target => target.HubspotContactId)
            .Distinct(StringComparer.Ordinal).ToArray();
        var dealIds = targets.Where(target => !RecentlyFailed(target, false)).Select(target => target.HubspotDealId)
            .Distinct(StringComparer.Ordinal).ToArray();
        var attemptedContacts = contactIds.ToHashSet(StringComparer.Ordinal);
        var attemptedDeals = dealIds.ToHashSet(StringComparer.Ordinal);
        var contacts = await FetchContactsAsync(contactIds, cancellationToken);
        var deals = await FetchDealsAsync(dealIds, cancellationToken);
        var ownerStatus = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var ownerId in deals.Values.Values.Where(deal => deal is not null && !deal.Archived &&
                     string.Equals(deal.Pipeline, pipelineId, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(deal.CoordinatorId))
                     .Select(deal => deal!.CoordinatorId!).Distinct(StringComparer.Ordinal))
            ownerStatus[ownerId] = await RefreshOwnerAsync(ownerId, lease, forceDirect, cancellationToken);

        var entries = new List<StudentCacheBatchEntry>(targets.Count);
        foreach (var target in targets)
        {
            var now = clock.GetUtcNow();
            var profile = oldProfiles.TryGetValue(target.Id, out var prior) &&
                          prior.AssociationGeneration == target.AssociationGeneration &&
                          string.Equals(prior.ContactIdAtFetch, target.HubspotContactId, StringComparison.Ordinal)
                ? prior : new StudentCrmCacheRecord(target.Id, target.AssociationGeneration, target.HubspotContactId);
            var dealSucceeded = deals.Values.TryGetValue(target.HubspotDealId, out var deal);
            var contactSucceeded = contacts.Values.TryGetValue(target.HubspotContactId, out var contact);
            if (dealSucceeded)
            {
                profile.State = deal?.State;
                profile.Pipeline = deal?.Pipeline;
                profile.TechnicalSpecialty = deal?.TechnicalSpecialty;
                profile.Specialty = deal?.Specialty;
                profile.CoordinatorId = deal?.CoordinatorId;
                profile.Archived = deal?.Archived;
                profile.DealState = deal is null || deal.Archived || !string.Equals(deal.Pipeline, pipelineId, StringComparison.Ordinal)
                    ? StudentCacheComponentState.Excluded : StudentCacheComponentState.Available;
                profile.DealFetchedAtUtc = now;
                profile.DealLastFailureAtUtc = null;
                profile.DealFailureCategory = null;
                if (deal is { PeriodRead: true })
                {
                    profile.Period = deal.Period;
                    profile.PeriodRead = true;
                    profile.PeriodFetchedAtUtc = now;
                    profile.PeriodLastFailureAtUtc = null;
                    profile.PeriodFailureCategory = null;
                }
                else if (deal is not null && profile.DealState == StudentCacheComponentState.Available)
                {
                    profile.PeriodLastFailureAtUtc = now;
                    profile.PeriodFailureCategory = "invalid_response";
                }
            }
            else if (attemptedDeals.Contains(target.HubspotDealId))
            {
                if (profile.DealFetchedAtUtc is null) profile.DealState = StudentCacheComponentState.Error;
                profile.DealLastFailureAtUtc = now;
                profile.DealFailureCategory = deals.Failures.GetValueOrDefault(target.HubspotDealId, "invalid_response");
                profile.PeriodLastFailureAtUtc = now;
                profile.PeriodFailureCategory = profile.DealFailureCategory;
            }
            if (contactSucceeded)
            {
                profile.FirstName = contact!.FirstName;
                profile.LastName = contact.LastName;
                profile.Identification = contact.Identification;
                profile.Email = contact.Email;
                profile.Phone = contact.Phone;
                profile.ContactState = StudentCacheComponentState.Available;
                profile.ContactFetchedAtUtc = now;
                profile.ContactLastFailureAtUtc = null;
                profile.ContactFailureCategory = null;
            }
            else if (attemptedContacts.Contains(target.HubspotContactId))
            {
                if (profile.ContactFetchedAtUtc is null) profile.ContactState = StudentCacheComponentState.Error;
                profile.ContactLastFailureAtUtc = now;
                profile.ContactFailureCategory = contacts.Failures.GetValueOrDefault(target.HubspotContactId, "invalid_response");
            }
            var excluded = dealSucceeded && profile.DealState == StudentCacheComponentState.Excluded;
            var ownerSucceeded = excluded || string.IsNullOrWhiteSpace(deal?.CoordinatorId) ||
                (ownerStatus.TryGetValue(deal.CoordinatorId, out var ok) && ok);
            entries.Add(new(profile, dealSucceeded && (excluded || (contactSucceeded && ownerSucceeded))));
        }
        if (workId is { } activeWork)
        {
            var result = await repository.PublishWorkBatchAsync(activeWork, entries, lease.HolderId, lease.Generation, cancellationToken);
            if (result is null) throw new InvalidOperationException("Se perdió la coordinación del lote.");
            return new(targets.Count, result.Succeeded, result.Failed);
        }
        var succeeded = 0;
        var failed = 0;
        foreach (var entry in entries)
        {
            var published = await repository.PublishProfileAsync(entry.Profile, lease.HolderId, lease.Generation, cancellationToken);
            if (published && entry.SourceSucceeded) succeeded++; else failed++;
        }
        return new(targets.Count, succeeded, failed);
    }

    private async Task<(Dictionary<string, StudentContactProjection> Values, Dictionary<string, string> Failures)> FetchContactsAsync(string[] ids, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, StudentContactProjection>(StringComparer.Ordinal);
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ids.Length == 0) return (values, failures);
        try
        {
            var result = await source.ReadCacheContactsAsync(ids, cancellationToken);
            foreach (var item in result.Values) values.Add(item.Key, item.Value);
            foreach (var id in result.UnresolvedIds)
                try { values[id] = await source.ReadCacheContactAsync(id, cancellationToken); }
                catch (InvalidOperationException error) { failures[id] = StudentCrmFailure.Category(error); }
        }
        catch (InvalidOperationException error) { foreach (var id in ids) failures[id] = StudentCrmFailure.Category(error); }
        return (values, failures);
    }

    private async Task<(Dictionary<string, StudentDealProjection?> Values, Dictionary<string, string> Failures)> FetchDealsAsync(string[] ids,
        CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, StudentDealProjection?>(StringComparer.Ordinal);
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ids.Length == 0) return (values, failures);
        try
        {
            var result = await source.ReadCacheDealsAsync(ids, cancellationToken);
            foreach (var item in result.Values) values.Add(item.Key, item.Value);
            foreach (var id in result.UnresolvedIds)
                try { values[id] = await source.ReadCacheDealAsync(id, cancellationToken); }
                catch (InvalidOperationException error) { failures[id] = StudentCrmFailure.Category(error); }
        }
        catch (InvalidOperationException error) { foreach (var id in ids) failures[id] = StudentCrmFailure.Category(error); }
        return (values, failures);
    }

    private async Task<bool> RefreshOwnerAsync(string ownerId, StudentCacheLeaseToken lease, bool forceRefresh, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var record = await repository.FindOwnerAsync(ownerId, cancellationToken) ?? new StudentCrmOwnerCacheRecord { OwnerId = ownerId };
        if (!forceRefresh && !StudentCacheFreshness.NeedsRefresh(record.FetchedAtUtc, now, TimeSpan.FromHours(8))) return true;
        if (!forceRefresh && record.LastFailureAtUtc is { } failure && failure <= now && now - failure < TimeSpan.FromMinutes(2)) return false;
        var succeeded = true;
        try
        {
            var owner = await owners.FindCacheOwnerByIdAsync(ownerId, cancellationToken);
            record.Name = owner?.Name;
            record.Email = owner?.Email;
            record.Active = owner?.Active;
            record.State = owner is null ? StudentCacheComponentState.Excluded : StudentCacheComponentState.Available;
            record.FetchedAtUtc = clock.GetUtcNow();
            record.LastFailureAtUtc = null;
            record.FailureCategory = null;
        }
        catch (InvalidOperationException error)
        {
            if (record.FetchedAtUtc is null) record.State = StudentCacheComponentState.Error;
            record.LastFailureAtUtc = clock.GetUtcNow();
            record.FailureCategory = StudentCrmFailure.Category(error);
            succeeded = false;
        }
        return await repository.PublishOwnerAsync(record, lease.HolderId, lease.Generation, cancellationToken) && succeeded;
    }
}
