namespace Hub.Models.Routes;

/// <summary>Agrupa versiones de una plantilla sin período.</summary>
public sealed class Route
{
    private Route() { }

    public Route(Guid id, Guid createdByUserId, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty || createdByUserId == Guid.Empty)
            throw new ArgumentException("Los identificadores son obligatorios.");
        Id = id;
        CreatedByUserId = createdByUserId;
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
}
