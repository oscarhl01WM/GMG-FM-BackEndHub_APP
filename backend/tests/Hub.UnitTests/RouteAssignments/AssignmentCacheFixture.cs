using Hub.Business.Students;
using Hub.Models.Students;
using Hub.UnitTests.Students;

namespace Hub.UnitTests.RouteAssignments;

internal sealed class AssignmentCacheFixture
{
    public StudentCacheServiceTests.Store Store { get; } = new();
    public StudentCacheService Service => new(Store, TimeProvider.System, TimeSpan.FromHours(8), 100);

    public StudentCrmCacheRecord Add(StudentReference reference, string? state = "Activo", string? ownerId = null)
    {
        var now = DateTimeOffset.UtcNow;
        var profile = new StudentCrmCacheRecord(reference.Id, reference.AssociationGeneration, reference.HubspotContactId)
        {
            State = state, CoordinatorId = ownerId, DealState = StudentCacheComponentState.Available,
            ContactState = StudentCacheComponentState.Available, DealFetchedAtUtc = now, ContactFetchedAtUtc = now
        };
        Store.Profiles[reference.Id] = profile;
        return profile;
    }

    public void SetOwner(string id, string? name, string? email, bool? active) => Store.Owners[id] = new()
    {
        OwnerId = id, Name = name, Email = email, Active = active,
        State = StudentCacheComponentState.Available, FetchedAtUtc = DateTimeOffset.UtcNow
    };
}
