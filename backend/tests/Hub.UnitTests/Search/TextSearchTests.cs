using Hub.Business.Search;
using Xunit;

namespace Hub.UnitTests.Search;

public sealed class TextSearchTests
{
    [Theory]
    [InlineData("María Fernández", "MARIA", true)]
    [InlineData("Maria Fernandez", "FERNÁNDEZ", true)]
    [InlineData("Formacio\u0301n técnica", "formación TECNICA", true)]
    [InlineData("Año lectivo", "AÑO", true)]
    [InlineData("Año lectivo", "ano", false)]
    [InlineData("nino", "niño", false)]
    [InlineData("pingüino", "PINGUINO", true)]
    [InlineData("Valor 0", "0", true)]
    [InlineData(null, "dato", false)]
    [InlineData(null, " ", true)]
    public void FindsTextWithoutAccentsWhileKeepingEnyeDistinct(string? value, string? search, bool expected) =>
        Assert.Equal(expected, TextSearch.Contains(value, search));
}
