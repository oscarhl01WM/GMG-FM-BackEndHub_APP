using Hub.Business.RouteAssignments;
using Hub.Models.RouteAssignments;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityAssignmentStagingTests
{
    [Fact]
    public void RejectsUnprotectedStagingWithoutAddingRows()
    {
        using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>().UseSqlServer("Server=127.0.0.1;Database=Unused;Integrated Security=true").Options);
        Assert.Throws<InvalidOperationException>(() => new ActivityAssignmentStaging(db).Stage([], []));
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public void MapsExactIdentityAndSnapshotsWithoutChangingDomainObject()
    {
        var assignment = new ActivityAssignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            "[\"criterio\"]", "{\"principalSource\":{}}");
        var type = Guid.NewGuid();
        var row = ActivityAssignmentStaging.ToRow(new(assignment,type));
        Assert.Equal(assignment.Id,row.Id);
        Assert.Equal(assignment.StudentId,row.StudentId);
        Assert.Equal(type,row.TypeId);
        Assert.Equal(assignment.CriterionSnapshot,row.CriterionSnapshot);
        Assert.Equal(assignment.TemplateSnapshot,row.TemplateSnapshot);
        Assert.Equal(0,row.Status);
    }
}
