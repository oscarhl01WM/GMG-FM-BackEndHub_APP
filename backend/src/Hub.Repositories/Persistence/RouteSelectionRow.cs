namespace Hub.Repositories.Persistence;

public sealed class RouteSelectionRow
{
    public Guid Id { get; set; }
    public Guid ActorId { get; set; }
    public Guid Revision { get; set; }
    public string ManualJson { get; set; } = "[]";
    public string FilteredJson { get; set; } = "[]";
    public string ExcludedJson { get; set; } = "[]";
}
