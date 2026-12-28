using Hub.Models.Routes;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RouteModelTests
{
    private static readonly Guid Actor = Guid.Parse("20000000-0000-0000-0000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RouteKeepsIdentityAndCreator()
    {
        var id = Guid.NewGuid();
        var route = new Route(id, Actor, Now);
        Assert.Equal(id, route.Id);
        Assert.Equal(Actor, route.CreatedByUserId);
        Assert.Equal(Now, route.CreatedAt);
    }

    [Fact]
    public void InitialVersionKeepsItsOwnNameAndStartsActive()
    {
        var routeId = Guid.NewGuid();
        var version = new RouteVersion(Guid.NewGuid(), routeId, 1, "Ruta inicial", true, null, Actor, Now);
        Assert.Equal(routeId, version.RouteId);
        Assert.Equal(1, version.VersionNumber);
        Assert.Equal("Ruta inicial", version.Name);
        Assert.True(version.IsActive);
        Assert.Null(version.BasedOnVersionId);
    }

    [Fact]
    public void CopyCanKeepOriginAndInactiveStateWithoutChangingSource()
    {
        var routeId = Guid.NewGuid();
        var origin = new RouteVersion(Guid.NewGuid(), routeId, 1, "Origen", false, null, Actor, Now);
        var copy = new RouteVersion(Guid.NewGuid(), routeId, 2, "Copia", origin.IsActive, origin.Id, Actor, Now);
        Assert.Equal(origin.Id, copy.BasedOnVersionId);
        Assert.False(copy.IsActive);
        Assert.Equal("Origen", origin.Name);
        Assert.False(origin.IsActive);
    }

    [Fact]
    public void RepeatedActivityAndRequirementOccurrencesHaveIndependentIdentity()
    {
        var versionId = Guid.NewGuid();
        var activityId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var first = new RouteVersionActivity(Guid.NewGuid(), versionId, activityId, 1);
        var second = new RouteVersionActivity(Guid.NewGuid(), versionId, activityId, 2);
        var requirement = new RouteVersionRequirement(Guid.NewGuid(), versionId, typeId, 3);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.ActivityId, second.ActivityId);
        Assert.Equal(typeId, requirement.ActivityTypeId);
    }

    [Fact]
    public void InvalidVersionIdentifiersAndPositionAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new Route(Guid.Empty, Actor, Now));
        Assert.Throws<ArgumentException>(() => new RouteVersion(Guid.NewGuid(), Guid.NewGuid(), 0, "Ruta", true, null, Actor, Now));
        Assert.Throws<ArgumentException>(() => new RouteVersionActivity(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0));
        Assert.Throws<ArgumentException>(() => new RouteVersionRequirement(Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, 1));
    }
    [Fact]
    public void StateChangeLeavesVersionContentUntouched()
    {
        var routeId = Guid.NewGuid();
        var version = new RouteVersion(Guid.NewGuid(), routeId, 1, "Nombre", true, null, Actor, Now);
        version.SetStatus(false);
        Assert.False(version.IsActive);
        Assert.Equal("Nombre", version.Name);
        Assert.Equal(routeId, version.RouteId);
    }

    [Fact]
    public void NameReservationKeepsTheFullKeyAndOwner()
    {
        var key = new string('A', 600);
        var owner = Guid.NewGuid();
        var hash = new byte[32];
        var reservation = new RouteNameReservation(Guid.NewGuid(), owner, key, hash);
        hash[0] = 1;
        Assert.Equal(owner, reservation.RouteId);
        Assert.Equal(key, reservation.ComparisonKey);
        Assert.Equal(0, reservation.KeyHash[0]);
        Assert.Throws<ArgumentException>(() => new RouteNameReservation(Guid.NewGuid(), owner, key, new byte[2]));
    }
}
