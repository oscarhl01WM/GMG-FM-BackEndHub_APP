using System.Text.Json;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultEvaluationServiceTests
{
    [Fact]
    public void PreviewDoesNotMutatePreviousValuesAndAChangedSaveIsReevaluated()
    {
        var field = Guid.NewGuid(); var assignment = Guid.NewGuid();
        var configuration = new AssignmentResultConfiguration(new("passFail", null),
            new(1, [], [], [new(field, "Detalle", "text", true)]));
        var previous = ActivityResultValueFactory.Empty(configuration);
        var proposed = new ActivityResultValues(JsonSerializer.SerializeToElement(true), [], [new(field, JsonSerializer.SerializeToElement("completo"))]);
        var preview = ActivityResultEvaluationService.Evaluate(assignment, configuration, previous, proposed, SyncEvidenceReadResult.AuthoritativeAbsent(), false);
        Assert.True(preview.WouldComplete);
        Assert.Null(previous.CriterionValue);
        var changed = proposed with { Fields = [new(field, JsonSerializer.SerializeToElement("  "))] };
        var saveEvaluation = ActivityResultEvaluationService.Evaluate(assignment, configuration, previous, changed, SyncEvidenceReadResult.AuthoritativeAbsent(), false);
        Assert.False(saveEvaluation.WouldComplete);
        Assert.Contains(field, saveEvaluation.MissingRequiredFieldIds);
    }

    [Fact]
    public void UnavailableEvidenceAndAStaleVersionCannotAuthorizeSaving()
    {
        var configuration = new AssignmentResultConfiguration(new("attendance", null), new(1, [], [], []));
        var values = ActivityResultValueFactory.Empty(configuration);
        Assert.Throws<InvalidOperationException>(() => ActivityResultEvaluationService.Evaluate(Guid.NewGuid(), configuration, values, values,
            SyncEvidenceReadResult.Unavailable(), false));
        Assert.False(ActivityResultWriteGuards.VersionMatches("none", Guid.NewGuid()));
        Assert.False(ActivityResultWriteGuards.VersionMatches(Guid.NewGuid().ToString("D"), Guid.NewGuid()));
    }
}