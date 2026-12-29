namespace Hub.Repositories.Persistence;

public sealed class RoutePreviewRow
{
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid RouteVersionId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public bool IsInvalidated { get; set; }
}

public sealed class RoutePreviewBusinessRow
{
    public Guid PreviewId { get; set; }
    public Guid StudentId { get; set; }
    public string DraftJson { get; set; } = "";
    public string? OmissionCode { get; set; }
}

public sealed class RouteAssignmentOperationRow
{
    public Guid Id { get; set; }
    public Guid PreviewId { get; set; }
    public Guid ActorId { get; set; }
    public byte[] KeyHash { get; set; } = [];
    public string IdempotencyKey { get; set; } = "";
    public string RequestFingerprint { get; set; } = "";
    public int Status { get; set; }
}

public sealed class RouteAssignmentOperationItemRow
{
    public Guid OperationId { get; set; }
    public Guid PreviewId { get; set; }
    public Guid StudentId { get; set; }
    public int Status { get; set; }
    public string? Code { get; set; }
    public string? Message { get; set; }
}
