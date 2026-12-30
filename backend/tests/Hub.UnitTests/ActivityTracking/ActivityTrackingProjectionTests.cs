using Hub.Business.ActivityTracking;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class ActivityTrackingProjectionTests
{
    [Fact]
    public void HistoricalFieldsUseAssignmentAndFieldIdentitySeparately()
    {
        var fieldId = Guid.NewGuid();
        var oldId = Guid.NewGuid();
        var newId = Guid.NewGuid();
        var template = new TrackingTemplate(true, [new(fieldId, "Comentarios")]);
        var results = new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>
        { [new(oldId, fieldId)] = new("available", "Permiso pendiente"), [new(newId, fieldId)] = new("available", "Permiso recibido") });
        Assert.Equal("Permiso pendiente", Assert.Single(ActivityTrackingProjection.Fields(oldId, template, results).Items).Display);
        Assert.Equal("Permiso recibido", Assert.Single(ActivityTrackingProjection.Fields(newId, template, results).Items).Display);
    }

    [Fact]
    public void MissingAndUnavailableFieldsRemainDistinct()
    {
        var assignmentId = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var absent = Guid.NewGuid();
        var template = new TrackingTemplate(true, [new(missing, "Precio"), new(absent, "Comentarios")]);
        var results = new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>
        { [new(assignmentId, missing)] = new("missing") });
        var fields = ActivityTrackingProjection.Fields(assignmentId, template, results).Items;
        Assert.Equal("missing", fields[0].State);
        Assert.Equal("unavailable", fields[1].State);
        Assert.Equal("unavailable", ActivityTrackingProjection.Fields(assignmentId, ActivityTrackingProjection.ReadTemplate("not json"), results).State);
    }

    [Fact]
    public void MissingFieldIdentityNeverUsesAResultProvidedForAnEmptyId()
    {
        var assignmentId = Guid.NewGuid();
        var template = new TrackingTemplate(true, [new(Guid.Empty, "Comentarios")]);
        var results = new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>
        { [new(assignmentId, Guid.Empty)] = new("missing") });
        Assert.Equal("unavailable", Assert.Single(ActivityTrackingProjection.Fields(assignmentId, template, results).Items).State);
    }

    [Fact]
    public void ConfirmedMissingResultCanRemainPendingWithoutBeingUnavailable()
    {
        var id = Guid.NewGuid();
        var results = new TrackingResults(new Dictionary<Guid, TrackingEvaluation>
        { [id] = new(new("available", "pending"), new("missing")) }, new Dictionary<TrackingFieldKey, TrackingValue>());
        var evaluation = ActivityTrackingProjection.Evaluation(id, results);
        Assert.Equal("pending", evaluation.ActivityState.Value);
        Assert.Equal("missing", evaluation.Result.State);
    }

    [Fact]
    public void DisplaysExplicitZeroAndFalseLabelsWithoutTreatingThemAsMissing()
    {
        var assignmentId = Guid.NewGuid(); var zero = Guid.NewGuid(); var no = Guid.NewGuid();
        var template = new TrackingTemplate(true, [new(zero, "Valor"), new(no, "Respuesta")]);
        var results = new TrackingResults(new Dictionary<Guid, TrackingEvaluation>(), new Dictionary<TrackingFieldKey, TrackingValue>
        { [new(assignmentId, zero)] = new("available", "0"), [new(assignmentId, no)] = new("available", "false") });
        var fields = ActivityTrackingProjection.Fields(assignmentId, template, results).Items;
        Assert.Equal("0", fields[0].Display);
        Assert.Equal("false", fields[1].Display);
        Assert.All(fields, field => Assert.Equal("available", field.State));
    }
}
