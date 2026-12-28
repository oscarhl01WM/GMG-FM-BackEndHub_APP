using Hub.Business.Activities;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityConfigurationRulesTests
{
    private const string Remote = """[{"id":"10000000-0000-0000-0000-000000000001","name":"País","propertyType":"text","isLocal":false,"isRequiredForCompletion":true,"internalName":"pais","options":null}]""";

    [Fact]
    public void AllowsChangingRequiredFlagWithoutChangingCrmMetadata()
    {
        var proposed = Remote.Replace("true", "false");
        Assert.True(ActivityConfigurationRules.IsValid(Remote, proposed));
    }

    [Fact]
    public void RejectsChangingOrRemovingCrmProperty()
    {
        Assert.False(ActivityConfigurationRules.IsValid(Remote, Remote.Replace("País", "Otro")));
        Assert.False(ActivityConfigurationRules.IsValid(Remote, "[]"));
    }

    [Fact]
    public void RejectsNewLocalSelectionButPreservesExistingSelection()
    {
        const string local = """[{"id":"20000000-0000-0000-0000-000000000002","name":"Modalidad","propertyType":"select","isLocal":true,"isRequiredForCompletion":false,"internalName":null,"options":[{"value":"a","label":"A","hidden":false}]}]""";
        Assert.False(ActivityConfigurationRules.IsValid("[]", local));
        Assert.True(ActivityConfigurationRules.IsValid(local, local));
    }

    [Fact]
    public void RejectsMalformedFieldsAndInventedRemoteProperties()
    {
        Assert.False(ActivityConfigurationRules.IsValid("[]", "{}"));
        Assert.False(ActivityConfigurationRules.IsValid("[]", Remote));
    }
}
