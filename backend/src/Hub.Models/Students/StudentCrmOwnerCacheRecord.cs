namespace Hub.Models.Students;

/// <summary>Datos mínimos de propietario para resolver coordinación.</summary>
public sealed class StudentCrmOwnerCacheRecord
{
    public required string OwnerId { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
    public bool? Active { get; set; }
    public DateTimeOffset? FetchedAtUtc { get; set; }
    public DateTimeOffset? LastFailureAtUtc { get; set; }
    public string? FailureCategory { get; set; }
    public StudentCacheComponentState State { get; set; }
}
