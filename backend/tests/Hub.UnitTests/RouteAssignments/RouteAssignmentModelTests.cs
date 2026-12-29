using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentModelTests
{
    [Fact]
    public void NewAssignmentKeepsIdentityVersionAndBecomesHistoricalWithoutChangingThem()
    {
        var id = Guid.NewGuid();
        var student = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var at = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(-6));
        byte[] token = [1, 2, 3];
        var assignment = new RouteAssignment(id, student, versionId, actor, at, token);
        token[0] = 9;
        var returnedToken = assignment.Version;
        returnedToken[1] = 9;

        Assert.Equal(RouteAssignmentStatus.Active, assignment.Status);
        Assert.Equal(new byte[] { 1, 2, 3 }, assignment.Version);
        Assert.Equal(at.ToUniversalTime(), assignment.CreatedAtUtc);
        assignment.MarkHistorical();
        Assert.Equal(RouteAssignmentStatus.Historical, assignment.Status);
        Assert.Equal((id, student, versionId, actor),
            (assignment.Id, assignment.StudentId, assignment.RouteVersionId, assignment.CreatedByUserId));
    }

    [Fact]
    public void RouteAssignmentRejectsMissingIdentity()
    {
        Assert.Throws<ArgumentException>(() => new RouteAssignment(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => new RouteAssignment(Guid.NewGuid(), Guid.Empty, Guid.NewGuid(),
            Guid.NewGuid(), DateTimeOffset.UtcNow));
    }
}
