using Hub.Business.RouteAssignments;
using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class ActivityAssignmentSnapshotTests
{
    [Fact]
    public void FactoryPreservesLinkedNumericPropertyIdentityInSnapshot()
    {
        var modules = new List<ActivityModule> { new(Guid.NewGuid(), "Unidad", new("attendance", null)) };
        var properties = new List<SpecialPropertyView> { new(Guid.NewGuid(), "Cantidad", "number", false, true, "cantidad_interna", null) };
        var detail = Detail(modules, []) with { SpecialProperties = properties,
            ActivityTemplate = new ActivityTemplateView(1, properties, modules, []) };
        var assignment = new ActivityAssignmentSnapshotFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            detail, "catalog-revision", DateTimeOffset.UtcNow);
        var snapshot = ActivityTemplateRules.Read(assignment.TemplateSnapshot);
        var captured = Assert.Single(snapshot.SpecialProperties);
        Assert.Equal("number", captured.PropertyType);
        Assert.Equal("cantidad_interna", captured.InternalName);
        Assert.True(captured.IsRequiredForCompletion);
    }

    [Fact]
    public void FactoryFreezesPrincipalPropertyAndSourceValue()
    {
        var modules = new List<ActivityModule> { new(Guid.NewGuid(), "Unidad", new("attendance", null)) };
        var detail = Detail(modules, []) with { PrincipalSource = new("programas", "multiSelect", "taller_01") };
        var assignment = new ActivityAssignmentSnapshotFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            detail, "catalog-revision", DateTimeOffset.UtcNow);
        using var json = System.Text.Json.JsonDocument.Parse(assignment.TemplateSnapshot);
        var source = json.RootElement.GetProperty("principalSource");
        Assert.Equal("programas", source.GetProperty("internalName").GetString());
        Assert.Equal("multiSelect", source.GetProperty("propertyType").GetString());
        Assert.Equal("taller_01", source.GetProperty("sourceValue").GetString());
    }

    [Fact]
    public void ProtectedCatalogAndAssignmentCaptureTheSameTemplateIncludingPrincipalSource()
    {
        var modules = new List<ActivityModule> { new(Guid.NewGuid(), "Unidad", new("attendance", null)) };
        var source = new ActivityPrincipalSource("programas", "select", "taller_01");
        var detail = Detail(modules, []) with { PrincipalSource = source };
        var assignment = new ActivityAssignmentSnapshotFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            detail, "catalog-revision", DateTimeOffset.UtcNow);
        var protectedTemplate = ActivityAssignmentSnapshotFactory.SerializeTemplate(detail.ActivityTemplate!, source);
        Assert.Equal(protectedTemplate, assignment.TemplateSnapshot);
        Assert.NotEqual(protectedTemplate, ActivityAssignmentSnapshotFactory.SerializeTemplate(detail.ActivityTemplate!, source with { SourceValue = "otro" }));
        Assert.NotEqual(protectedTemplate, ActivityAssignmentSnapshotFactory.SerializeTemplate(detail.ActivityTemplate!, null));
    }

    [Fact]
    public void FactoryCapturesValidatedCatalogConfigurationIndependently()
    {
        var modules = new List<ActivityModule> { new(Guid.NewGuid(), "Unidad original", new("attendance", null)) };
        var fields = new List<ActivityLocalField> { new(Guid.NewGuid(), "Observaciones", "text", true) };
        var detail = Detail(modules, fields);
        var assignment = new ActivityAssignmentSnapshotFactory().Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            detail, "catalog-revision", DateTimeOffset.UtcNow);
        modules.Clear();
        fields.Clear();
        Assert.Contains("modules", assignment.CriterionSnapshot);
        Assert.Contains("Unidad original", assignment.TemplateSnapshot);
        Assert.Contains("Observaciones", assignment.TemplateSnapshot);
        Assert.Equal(detail.Id, assignment.ActivityId);
    }

    [Fact]
    public void FactoryBlocksHiddenInvalidOrChangedCatalogConfiguration()
    {
        var modules = new List<ActivityModule> { new(Guid.NewGuid(), "Unidad", new("attendance", null)) };
        var valid = Detail(modules, []);
        var factory = new ActivityAssignmentSnapshotFactory();
        ActivityAssignment Create(ActivityDetail value, string revision = "catalog-revision") =>
            factory.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), value, revision, DateTimeOffset.UtcNow);
        Assert.Equal("route_activity_hidden", Assert.Throws<ActivitySnapshotException>(() => Create(valid with { AvailableForSelection = false })).Code);
        Assert.Equal("activity_configuration_invalid", Assert.Throws<ActivitySnapshotException>(() =>
            Create(valid with { ActivityTemplate = valid.ActivityTemplate! with { Modules = [] } })).Code);
        Assert.Equal("activity_configuration_invalid", Assert.Throws<ActivitySnapshotException>(() =>
            Create(valid with { Criteria = [] })).Code);
        Assert.Equal("catalog_changed", Assert.Throws<ActivitySnapshotException>(() => Create(valid, "different")).Code);
    }

    private static ActivityDetail Detail(IReadOnlyList<ActivityModule> modules, IReadOnlyList<ActivityLocalField> fields) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Tipo", "Actividad", true, [], [new("modules", null)], "catalog-revision",
            Guid.NewGuid(), DateTimeOffset.UtcNow, null, null)
        { ActivityTemplate = new ActivityTemplateView(1, [], modules, fields), ConfigurationStatus = "ready" };

    [Fact]
    public void NewAssignmentKeepsCriterionModulesAndSpecialFieldsWhenCatalogChanges()
    {
        var criterion = "[{\"kind\":\"modules\"}]";
        var template = "{\"modules\":[{\"name\":\"Unidad 1\"}],\"specialProperties\":[{\"name\":\"Fecha\"}]}";
        var assignment = new ActivityAssignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            DateTimeOffset.UtcNow, criterion, template);
        criterion = "[{\"kind\":\"attendance\"}]";
        template = "{\"modules\":[],\"specialProperties\":[]}";

        Assert.Contains("modules", assignment.CriterionSnapshot);
        Assert.Contains("Unidad 1", assignment.TemplateSnapshot);
        Assert.Contains("Fecha", assignment.TemplateSnapshot);
        Assert.DoesNotContain("attendance", assignment.CriterionSnapshot);
        Assert.NotEqual(template, assignment.TemplateSnapshot);
    }

    [Fact]
    public void RetiringKeepsTheOriginalIdentityAndSnapshot()
    {
        var id = Guid.NewGuid();
        var assignment = new ActivityAssignment(id, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            DateTimeOffset.UtcNow, "criterion", "template");
        assignment.Retire();
        Assert.Equal(ActivityAssignmentStatus.Retired, assignment.Status);
        Assert.Equal(id, assignment.Id);
        Assert.Equal("criterion", assignment.CriterionSnapshot);
        Assert.Equal("template", assignment.TemplateSnapshot);
    }

    [Fact]
    public void ReusingAnAssignmentKeepsItsSnapshotAndExternallyStoredResult()
    {
        var student = Guid.NewGuid();
        var activity = Guid.NewGuid();
        var type = Guid.NewGuid();
        var existing = new ActivityAssignment(Guid.NewGuid(), student, activity, Guid.NewGuid(),
            DateTimeOffset.UtcNow, "original criterion", "original template");
        var results = new Dictionary<Guid, int> { [existing.Id] = 95 };
        var candidate = new ExistingActivityCandidate(existing.Id, student, activity, type,
            existing.AssignedAtUtc, true, true, null);

        var proposal = new RouteMatchingService().Match(new RouteMatchingInput(student,
            [new ConcreteRouteUnit(Guid.NewGuid(), activity, type, 1, true, true)], [], [candidate], []));

        Assert.Equal(existing.Id, Assert.Single(proposal.Units).ActivityAssignmentId);
        Assert.Equal("original criterion", existing.CriterionSnapshot);
        Assert.Equal("original template", existing.TemplateSnapshot);
        Assert.Equal(95, results[existing.Id]);
    }

    [Fact]
    public void AssignmentRequiresIdentityAndBothSnapshots()
    {
        Assert.Throws<ArgumentException>(() => new ActivityAssignment(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), DateTimeOffset.UtcNow, "criterion", "template"));
        Assert.Throws<ArgumentException>(() => new ActivityAssignment(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), DateTimeOffset.UtcNow, "", "template"));
    }
}
