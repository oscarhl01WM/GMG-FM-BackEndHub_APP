namespace Hub.Models.Routes;

/// <summary>Configuración identificable y estado independiente de una ruta.</summary>
public sealed class RouteVersion
{
    private RouteVersion() { }

    public RouteVersion(Guid id, Guid routeId, int versionNumber, string name, bool isActive,
        Guid? basedOnVersionId, Guid createdByUserId, DateTimeOffset createdAt)
    {
        if (id == Guid.Empty || routeId == Guid.Empty || createdByUserId == Guid.Empty ||
            basedOnVersionId == Guid.Empty || versionNumber < 1)
            throw new ArgumentException("Los identificadores y el número de versión deben ser válidos.");
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Id = id;
        RouteId = routeId;
        VersionNumber = versionNumber;
        Name = name;
        IsActive = isActive;
        BasedOnVersionId = basedOnVersionId;
        CreatedByUserId = createdByUserId;
        CreatedAt = createdAt.ToUniversalTime();
    }

    public Guid Id { get; private set; }
    public Guid RouteId { get; private set; }
    public int VersionNumber { get; private set; }
    public string Name { get; private set; } = null!;
    public bool IsActive { get; private set; }
    public Guid? BasedOnVersionId { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public byte[] Version { get; private set; } = [];

    /// <summary>Modifica la disponibilidad sin alterar la composición.</summary>
    public void SetStatus(bool active) => IsActive = active;

    /// <summary>Actualiza el nombre sin cambiar la identidad ni el número de la versión.</summary>
    public void SetName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
    }
}
