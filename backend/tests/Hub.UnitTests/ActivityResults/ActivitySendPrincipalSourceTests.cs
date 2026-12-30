using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivitySendPrincipalSourceTests
{
    [Fact]
    public void HistoricAssignmentUsesTheStoredImmutableCatalogIdentity()
    {
        var type = new ActivityType(Guid.NewGuid(), "Programa", "programas", "multiSelect");
        var activity = new CatalogActivity(Guid.NewGuid(), type.Id, "curso_01", "Curso", true, "[]", "[]", Guid.NewGuid(), DateTimeOffset.UtcNow);
        var assignment = new ActivityAssignmentRow { Id = Guid.NewGuid(), ActivityId = activity.Id, TypeId = type.Id, TemplateSnapshot = "{}" };
        var result = ActivitySendPrincipalSourceResolver.Validate(assignment, activity, type);
        Assert.NotNull(result);
        Assert.Equal("programas", result.InternalName);
        Assert.Equal("curso_01", result.SourceValue);
    }

    [Fact]
    public void RejectsMismatchedOrMalformedSourceRatherThanGuessing()
    {
        var type = new ActivityType(Guid.NewGuid(), "Programa", "programas", "multiSelect");
        var activity = new CatalogActivity(Guid.NewGuid(), type.Id, "curso_01", "Curso", true, "[]", "[]", Guid.NewGuid(), DateTimeOffset.UtcNow);
        var assignment = new ActivityAssignmentRow { Id = Guid.NewGuid(), ActivityId = Guid.NewGuid(), TypeId = type.Id, TemplateSnapshot = "{}" };
        Assert.Null(ActivitySendPrincipalSourceResolver.Validate(assignment, activity, type));
        assignment.ActivityId = activity.Id;
        assignment.TemplateSnapshot = "{\"principalSource\":{\"internalName\":\"otro\"}}";
        Assert.Null(ActivitySendPrincipalSourceResolver.Validate(assignment, activity, type));
        assignment.TemplateSnapshot = "{\"principalSource\":{\"internalName\":\"otro\",\"propertyType\":\"multiSelect\",\"sourceValue\":\"curso_01\"}}";
        Assert.Null(ActivitySendPrincipalSourceResolver.Validate(assignment, activity, type));
    }
}
