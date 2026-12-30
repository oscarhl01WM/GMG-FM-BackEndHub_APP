using Hub.Models.ActivityResults;

namespace Hub.Business.ActivityResults;

/// <summary>Transiciones ordinarias; la persistencia debe aplicarlas con exclusión transaccional.</summary>
public static class SendDispatchState
{
    public static bool CanTransition(SendState from, SendState to) => (from, to) switch
    {
        (SendState.Queued, SendState.Dispatching or SendState.AlreadyPresent or SendState.FailedNotApplied or SendState.Cancelled) => true,
        (SendState.Dispatching, SendState.Confirmed or SendState.FailedNotApplied or SendState.Unknown) => true,
        _ => false
    };

    /// <summary>Una caída posterior a la marca de despacho no permite suponer que no se aplicó.</summary>
    public static SendState RecoverAfterInterruption(SendState state) => state switch
    {
        SendState.Dispatching => SendState.Unknown,
        SendState.Queued or SendState.Confirmed or SendState.AlreadyPresent or SendState.FailedNotApplied or SendState.Unknown or SendState.Cancelled => state,
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };
}
