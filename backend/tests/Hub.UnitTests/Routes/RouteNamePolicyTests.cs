using Hub.Business.Routes;
using Xunit;

namespace Hub.UnitTests.Routes;

public sealed class RouteNamePolicyTests
{
    [Theory]
    [InlineData("  FORMACION  ", "Formación")]
    [InlineData("Niño", "nino")]
    [InlineData("Café", "Cafe\u0301")]
    public void ComparisonIgnoresApprovedDifferences(string first, string second)
    {
        Assert.Equal(RouteNamePolicy.ComparisonKey(first), RouteNamePolicy.ComparisonKey(second));
    }

    [Theory]
    [InlineData("A B", "AB")]
    [InlineData("A-B", "AB")]
    [InlineData("AE", "Æ")]
    public void ComparisonPreservesInternalSpacesPunctuationAndDistinctLetters(string first, string second)
    {
        Assert.NotEqual(RouteNamePolicy.ComparisonKey(first), RouteNamePolicy.ComparisonKey(second));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyNamesAreRejected(string? name)
    {
        Assert.ThrowsAny<ArgumentException>(() => RouteNamePolicy.ComparisonKey(name!));
    }

    [Fact]
    public void ComparisonDoesNotTruncateLongNames()
    {
        var prefix = new string('a', 600);
        Assert.NotEqual(RouteNamePolicy.ComparisonKey(prefix + "a"), RouteNamePolicy.ComparisonKey(prefix + "b"));
    }
    [Fact]
    public void HashIsStableAndUsesTheCompleteKey()
    {
        var first = RouteNamePolicy.ComparisonKey("Árbol");
        var same = RouteNamePolicy.ComparisonKey(" arbol ");
        Assert.Equal(RouteNamePolicy.Hash(first), RouteNamePolicy.Hash(same));
        Assert.NotEqual(RouteNamePolicy.Hash(first), RouteNamePolicy.Hash(first + "x"));
    }
}
