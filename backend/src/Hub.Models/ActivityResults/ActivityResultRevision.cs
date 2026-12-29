namespace Hub.Models.ActivityResults;

/// <summary>Instantánea inmutable de una revisión de resultado.</summary>
public sealed class ActivityResultRevision
{
    public ActivityResultRevision(Guid id, Guid resultId, Guid actorId, DateTimeOffset createdAt, string values)
    {
        if (id == Guid.Empty || resultId == Guid.Empty || actorId == Guid.Empty || createdAt == default)
            throw new ArgumentException("La identidad, el actor y la fecha de revisión son obligatorios.");
        ActivityResult.ValidateValues(values);
        Id = id;
        ResultId = resultId;
        ActorId = actorId;
        CreatedAt = createdAt.ToUniversalTime();
        Values = values;
    }

    public Guid Id { get; }
    public Guid ResultId { get; }
    public Guid ActorId { get; }
    public DateTimeOffset CreatedAt { get; }
    public string Values { get; }
}