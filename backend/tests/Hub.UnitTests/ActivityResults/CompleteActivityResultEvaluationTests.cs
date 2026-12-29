using System.Text.Json;
using Hub.Business.Activities;
using Hub.Business.ActivityResults;
using Hub.Business.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class CompleteActivityResultEvaluationTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void EvaluatesRequiredFieldsSeparatelyFromApprovalAndPreservesText()
    {
        var required = Guid.NewGuid();
        var optional = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("minimumGrade", 70),
            new(1, [new(required, "Dato", "text", false, true, "dato", null)], [],
                [new(optional, "Local", "text", false)]));
        var values = new ActivityResultValues(J(70), [], [new(required, J("   ")), new(optional, J(" dato "))]);
        var first = ActivityResultEvaluator.Evaluate(configuration, values, null);
        Assert.Equal("passed", first.CriterionState);
        Assert.False(first.WouldComplete);
        Assert.Equal(new[] { required }, first.MissingRequiredFieldIds);
        Assert.Equal(" dato ", values.Fields[1].Value!.Value.GetString());
        var complete = values with { Fields = [new(required, J(" listo ")), new(optional, null)] };
        Assert.True(ActivityResultEvaluator.Evaluate(configuration, complete, null).WouldComplete);
    }

    [Fact]
    public void RejectsMissingDuplicateAndForeignFieldIds()
    {
        var field = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("attendance", null),
            new(1, [], [], [new(field, "Dato", "text", true)]));
        Assert.Throws<ArgumentException>(() => ActivityResultEvaluator.Evaluate(configuration, new(J(true), [], []), null));
        Assert.Throws<ArgumentException>(() => ActivityResultEvaluator.Evaluate(configuration, new(J(true), [], [new(field, null), new(field, null)]), null));
        Assert.Throws<ArgumentException>(() => ActivityResultEvaluator.Evaluate(configuration, new(J(true), [], [new(Guid.NewGuid(), null)]), null));
    }

    [Fact]
    public void RejectsCriterionAndModuleValuesInWrongShape()
    {
        var module = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("modules", null),
            new(1, [], [new(module, "Módulo", new("passFail", null))], []));
        Assert.Throws<ArgumentException>(() => ActivityResultEvaluator.Evaluate(configuration, new(J(true), [new(module, J(true))], []), null));
        Assert.Throws<ArgumentException>(() => ActivityResultEvaluator.Evaluate(configuration, new(null, [], []), null));
        Assert.True(ActivityResultEvaluator.Evaluate(configuration, new(null, [new(module, J(true))], []), null).WouldComplete);
    }
}