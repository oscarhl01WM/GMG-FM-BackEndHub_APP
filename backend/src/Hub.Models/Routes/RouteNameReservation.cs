namespace Hub.Models.Routes;

/// <summary>Reserva una clave de nombre para una ruta y todas sus versiones.</summary>
public sealed class RouteNameReservation
{
    private RouteNameReservation() { }

    public RouteNameReservation(Guid id, Guid routeId, string comparisonKey, byte[] keyHash)
    {
        if (id == Guid.Empty || routeId == Guid.Empty) throw new ArgumentException("Los identificadores son obligatorios.");
        ArgumentException.ThrowIfNullOrWhiteSpace(comparisonKey);
        ArgumentNullException.ThrowIfNull(keyHash);
        if (keyHash.Length != 32) throw new ArgumentException("La huella debe tener 32 bytes.", nameof(keyHash));
        Id = id;
        RouteId = routeId;
        ComparisonKey = comparisonKey;
        KeyHash = keyHash.ToArray();
    }

    public Guid Id { get; private set; }
    public Guid RouteId { get; private set; }
    public string ComparisonKey { get; private set; } = null!;
    public byte[] KeyHash { get; private set; } = null!;
}
