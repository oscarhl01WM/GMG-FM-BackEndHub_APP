namespace Hub.Models.RouteAssignments;

public enum RouteAssignmentOperationStatus { Processing, Completed }
public enum RouteAssignmentOperationItemStatus { Pending, Applied, AlreadyAssigned, Skipped, Failed }

/// <summary>Identidad candidata de confirmación y resultados individuales.</summary>
/// <remarks>La unicidad y la persistencia atómica deben asegurarse en el repositorio transaccional.</remarks>
public sealed class RouteAssignmentOperation
{
    private readonly IReadOnlyList<RouteAssignmentOperationItem> items;

    public RouteAssignmentOperation(Guid id, Guid previewId, Guid actorId, string idempotencyKey,
        string requestFingerprint, IReadOnlyCollection<Guid> studentIds)
    {
        if (id == Guid.Empty || previewId == Guid.Empty || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(requestFingerprint) ||
            studentIds is null || studentIds.Count == 0 || studentIds.Contains(Guid.Empty) ||
            studentIds.Distinct().Count() != studentIds.Count)
            throw new ArgumentException("La operación requiere identidad, solicitud y negocios únicos válidos.");
        Id = id;
        PreviewId = previewId;
        ActorId = actorId;
        IdempotencyKey = idempotencyKey;
        RequestFingerprint = requestFingerprint;
        items = Array.AsReadOnly(studentIds.Select(studentId => new RouteAssignmentOperationItem(id, studentId)).ToArray());
    }

    public Guid Id { get; }
    public Guid PreviewId { get; }
    public Guid ActorId { get; }
    public string IdempotencyKey { get; }
    public string RequestFingerprint { get; }
    public IReadOnlyList<RouteAssignmentOperationItem> Items => items;
    public RouteAssignmentOperationStatus Status => items.All(x => x.Status != RouteAssignmentOperationItemStatus.Pending)
        ? RouteAssignmentOperationStatus.Completed : RouteAssignmentOperationStatus.Processing;

    public bool Matches(Guid actorId, Guid previewId, string key, string fingerprint) =>
        ActorId == actorId && PreviewId == previewId &&
        string.Equals(IdempotencyKey, key, StringComparison.Ordinal) &&
        string.Equals(RequestFingerprint, fingerprint, StringComparison.Ordinal);

    public void RecordResult(Guid studentId, RouteAssignmentOperationItemStatus status, string code, string message)
    {
        if (status == RouteAssignmentOperationItemStatus.Pending || !Enum.IsDefined(status) ||
            string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(message))
            throw new ArgumentException("El resultado debe tener un estado final, código y mensaje.");
        var item = items.SingleOrDefault(x => x.StudentId == studentId)
            ?? throw new ArgumentException("El negocio no pertenece a la operación.", nameof(studentId));
        item.RecordResult(status, code, message);
    }
}

/// <summary>Resultado candidato de un negocio dentro de una operación de confirmación.</summary>
public sealed class RouteAssignmentOperationItem
{
    internal RouteAssignmentOperationItem(Guid operationId, Guid studentId)
    { OperationId = operationId; StudentId = studentId; }

    public Guid OperationId { get; }
    public Guid StudentId { get; }
    public RouteAssignmentOperationItemStatus Status { get; private set; } = RouteAssignmentOperationItemStatus.Pending;
    public string? Code { get; private set; }
    public string? Message { get; private set; }

    internal void RecordResult(RouteAssignmentOperationItemStatus status, string code, string message)
    {
        if (Status != RouteAssignmentOperationItemStatus.Pending)
        {
            if (Status == status && Code == code && Message == message) return;
            throw new InvalidOperationException("Un resultado final no puede modificarse.");
        }
        Status = status;
        Code = code;
        Message = message;
    }
}
