using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityTemplateRulesTests
{
    private static ActivityTemplateView Empty() => new(1, [], [], []);

    [Fact]
    public void ModularActivityRequiresAtLeastOneValidModule()
    {
        var criterion = new ActivityCriterion("modules", null);
        Assert.False(ActivityTemplateRules.IsValid(Empty(), criterion, "[]"));
        var valid = Empty() with { Modules = [new(Guid.NewGuid(), "Módulo", new("attendance", null))] };
        Assert.True(ActivityTemplateRules.IsValid(valid, criterion, "[]"));
        Assert.False(ActivityTemplateRules.IsValid(valid with { Modules = [new(Guid.NewGuid(), "Módulo", criterion)] }, criterion, "[]"));
        Assert.False(ActivityTemplateRules.IsValid(valid with { Modules = [new(Guid.NewGuid(), "", new("attendance", null))] }, criterion, "[]"));
    }

    [Theory]
    [InlineData("passFail", null)]
    [InlineData("attendance", null)]
    [InlineData("minimumGrade", 70)]
    public void NonModularCriterionRejectsModulesAndAllowsLocalTextFields(string kind, int? minimum)
    {
        var criterion = new ActivityCriterion(kind, minimum is null ? null : (decimal)minimum.Value);
        var value = Empty() with { LocalFields = [new(Guid.NewGuid(), "Notas", "text", false)] };
        Assert.True(ActivityTemplateRules.IsValid(value, criterion, "[]"));
        Assert.False(ActivityTemplateRules.IsValid(value with { Modules = [new(Guid.NewGuid(), "Módulo", new("attendance", null))] }, criterion, "[]"));
        Assert.False(ActivityTemplateRules.IsValid(value with { LocalFields = [new(Guid.NewGuid(), "Notas", "select", false)] }, criterion, "[]"));
        Assert.False(ActivityTemplateRules.IsValid(value, null, "[]"));
    }

    [Fact]
    public void RejectsChangingRemoteMetadataAndAllowsRequiredFlag()
    {
        var id = Guid.NewGuid();
        var before = new[] { new SpecialPropertyView(id, "País", "text", false, false, "pais", null) };
        var json = JsonSerializer.Serialize(before, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var criterion = new ActivityCriterion("attendance", null);
        var value = Empty() with { SpecialProperties = [before[0] with { IsRequiredForCompletion = true }] };
        Assert.True(ActivityTemplateRules.IsValid(value, criterion, json));
        Assert.False(ActivityTemplateRules.IsValid(value with { SpecialProperties = [before[0] with { InternalName = "otro" }] }, criterion, json));
    }
}
