using Hub.Repositories.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class StudentRouteSourceAvailabilityTests
{
    [Fact]
    public async Task MissingBusinessSourceReportsFeatureUnavailableBeforeAccessingDatabase()
    {
        var query = new SqlStudentRouteQuery(null!, [], null!, null!, null!);
        var result = await query.FindAsync(Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Equal("assignment_source_not_configured", result.Code);
    }
}
