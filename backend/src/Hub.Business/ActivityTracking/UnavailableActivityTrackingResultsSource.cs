namespace Hub.Business.ActivityTracking;

/// <summary>Mientras SEG-01 no esté integrado, los valores omitidos son indisponibles.</summary>
public sealed class UnavailableActivityTrackingResultsSource : IActivityTrackingResultsSource
{
    public Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        IReadOnlyList<TrackingFieldKey> authorizedFieldKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authorizedAssignmentIds);
        ArgumentNullException.ThrowIfNull(authorizedFieldKeys);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(),
            new Dictionary<TrackingFieldKey, TrackingValue>()));
    }
}
