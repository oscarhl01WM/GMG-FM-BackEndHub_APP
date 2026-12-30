namespace Hub.Models.ActivityResults;

/// <summary>Estado durable de una solicitud de envío de resultado.</summary>
public enum SendState
{
    Queued,
    Dispatching,
    Confirmed,
    AlreadyPresent,
    FailedNotApplied,
    Unknown,
    Cancelled
}
