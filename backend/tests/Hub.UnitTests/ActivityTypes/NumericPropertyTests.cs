using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Models.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.ActivityTypes;

public sealed class NumericPropertyTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("-12.345")]
    [InlineData("1e4")]
    public void NumericValuesAreValidAndPresent(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.True(ActivityResultValueRules.IsValidFieldValue("number", null, document.RootElement, null));
        Assert.True(ActivityResultValueRules.IsPresent(document.RootElement));
    }

    [Theory]
    [InlineData("\"12\"")]
    [InlineData("true")]
    [InlineData("[]")]
    public void NonNumericValuesAreRejected(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(ActivityResultValueRules.IsValidFieldValue("number", null, document.RootElement, null));
    }

    [Theory]
    [InlineData("9007199254740993")]
    [InlineData("1.00000000000000001")]
    [InlineData("1e400")]
    public void ValuesThatCannotRoundTripThroughTheBrowserAreRejected(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.False(ActivityResultValueRules.IsValidFieldValue("number", null, document.RootElement, null));
    }

    [Fact]
    public void OptionalNumberCanBeEmptyAndIsSupported()
    {
        Assert.True(ActivityType.IsSupportedPropertyType("number"));
        Assert.True(ActivityResultValueRules.IsValidFieldValue("number", null, null, null));
    }
}
