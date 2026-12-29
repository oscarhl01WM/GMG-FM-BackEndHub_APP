using System.Text.Json;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class PartialResultServiceTests
{
    [Fact]
    public void PersistedDocumentRoundTripsExplicitFalseAndPartialText()
    {
        var field = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("passFail", null),
            new(1, [], [], [new(field, "Detalle", "text", true)]));
        var original = new ActivityResultValues(JsonSerializer.SerializeToElement(false), [], [new(field, JsonSerializer.SerializeToElement(" avance "))]);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var loaded = JsonSerializer.Deserialize<ActivityResultValues>(JsonSerializer.Serialize(original, options), options)!;
        Assert.Equal(" avance ", Assert.Single(loaded.Fields).Value!.Value.GetString());
        Assert.Equal("failed", ActivityResultEvaluator.Evaluate(configuration, loaded, loaded).CriterionState);
        Assert.False(ActivityResultEvaluator.Evaluate(configuration, loaded, loaded).WouldComplete);
    }
    [Fact]
    public void ANewResultKeepsEachConfiguredFieldAbsentAndNeverInventsValues()
    {
        var module = Guid.NewGuid(); var field = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("modules", null),
            new(1, [], [new(module, "Uno", new("passFail", null))], [new(field, "Detalle", "text", true)]));
        var values = ActivityResultValueFactory.Empty(configuration);
        Assert.Null(values.CriterionValue);
        Assert.Null(Assert.Single(values.Modules).Value);
        Assert.Null(Assert.Single(values.Fields).Value);
        var evaluation = ActivityResultEvaluator.Evaluate(configuration, values, null);
        Assert.Equal("pending", evaluation.CriterionState);
        Assert.Contains(field, evaluation.MissingRequiredFieldIds);
        Assert.False(evaluation.WouldComplete);
    }

    [Fact]
    public void EvaluatingAProposalDoesNotMutateItsPreviouslyStoredValues()
    {
        var field = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("passFail", null),
            new(1, [], [], [new(field, "Detalle", "text", true)]));
        var previous = ActivityResultValueFactory.Empty(configuration);
        var proposal = new ActivityResultValues(JsonSerializer.SerializeToElement(true), [], [new(field, JsonSerializer.SerializeToElement("listo"))]);
        Assert.True(ActivityResultEvaluator.Evaluate(configuration, proposal, previous).WouldComplete);
        Assert.Null(previous.CriterionValue);
        Assert.Null(Assert.Single(previous.Fields).Value);
    }
}