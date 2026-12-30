using Hub.Models.Students;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivitySendDestinationTests
{
    [Fact]
    public void UsesOnlyTheDealIdStoredForTheAssignedStudent()
    {
        var student = new StudentRecord(Guid.NewGuid(), "hubspot-deal-123", "contacto");
        var assignment = new ActivityAssignmentRow { Id = Guid.NewGuid(), StudentId = student.Id, Status = 0 };
        var destination = ActivitySendDestinationResolver.Validate(student, assignment);
        Assert.NotNull(destination);
        Assert.Equal("hubspot-deal-123", destination.BusinessCrmId);
        Assert.Equal(student.Id, destination.StudentId);
    }

    [Fact]
    public void RejectsDifferentOrRetiredAssignments()
    {
        var student = new StudentRecord(Guid.NewGuid(), "deal", "contacto");
        Assert.Null(ActivitySendDestinationResolver.Validate(student, new() { Id = Guid.NewGuid(), StudentId = Guid.NewGuid(), Status = 0 }));
        Assert.Null(ActivitySendDestinationResolver.Validate(student, new() { Id = Guid.NewGuid(), StudentId = student.Id, Status = 1 }));
        Assert.Null(ActivitySendDestinationResolver.Validate(student, null));
    }
}
