namespace Hub.Business.ActivityTracking;

public readonly record struct TrackingFieldKey(Guid AssignmentId, Guid FieldId);
public sealed record TrackingEvaluation(TrackingState ActivityState, TrackingValue Result);
public sealed record TrackingResults(IReadOnlyDictionary<Guid, TrackingEvaluation> Evaluations,
    IReadOnlyDictionary<TrackingFieldKey, TrackingValue> Fields);

/// <summary>La fuente propietaria recibe exclusivamente identidades autorizadas.</summary>
public interface IActivityTrackingResultsSource
{
    Task<TrackingResults> ReadAsync(IReadOnlyList<Guid> authorizedAssignmentIds,
        IReadOnlyList<TrackingFieldKey> authorizedFieldKeys, CancellationToken cancellationToken);
}
