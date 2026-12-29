using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultConfigurationTests
{
    private const string Criteria = """[{"kind":"minimumGrade","minimum":70}]""";
    private const string Template = """
        {"schemaVersion":1,"specialProperties":[],"modules":[],"localFields":[
          {"id":"11111111-1111-1111-1111-111111111111","name":"Detalle","propertyType":"text","isRequiredForCompletion":true}]}
        """;

    [Fact]
    public void ConfigurationIsBoundToTheBusinessAndRetirementPreventsMutation()
    {
        var student = Guid.NewGuid();
        var assignment = new Hub.Models.RouteAssignments.ActivityAssignment(Guid.NewGuid(), student, Guid.NewGuid(), Guid.NewGuid(),
            DateTimeOffset.UtcNow, Criteria, Template);
        Assert.Equal(70m, AssignmentResultConfiguration.Read(assignment, student, true).Criterion.Minimum);
        Assert.Throws<InvalidOperationException>(() => AssignmentResultConfiguration.Read(assignment, Guid.NewGuid(), false));
        assignment.Retire();
        Assert.Equal(70m, AssignmentResultConfiguration.Read(assignment, student, false).Criterion.Minimum);
        Assert.Throws<InvalidOperationException>(() => AssignmentResultConfiguration.Read(assignment, student, true));
    }
    [Fact]
    public void ReadsTheCapturedCriterionAndRequiredField()
    {
        var snapshot = AssignmentResultConfiguration.Read(Criteria, Template);
        Assert.Equal("minimumGrade", snapshot.Criterion.Kind);
        Assert.Equal(70m, snapshot.Criterion.Minimum);
        Assert.True(Assert.Single(snapshot.Template.LocalFields).IsRequiredForCompletion);
    }

    [Fact]
    public void RejectsMissingRequiredFlagInsteadOfDefaultingToFalse()
    {
        var invalid = Template.Replace("\"isRequiredForCompletion\":true", "\"other\":true");
        Assert.Throws<InvalidOperationException>(() => AssignmentResultConfiguration.Read(Criteria, invalid));
    }

    [Fact]
    public void RejectsInvalidCriterionAndUnsupportedTemplate()
    {
        Assert.Throws<InvalidOperationException>(() => AssignmentResultConfiguration.Read("[]", Template));
        Assert.Throws<InvalidOperationException>(() => AssignmentResultConfiguration.Read(Criteria, Template.Replace("\"schemaVersion\":1", "\"schemaVersion\":2")));
    }
}
