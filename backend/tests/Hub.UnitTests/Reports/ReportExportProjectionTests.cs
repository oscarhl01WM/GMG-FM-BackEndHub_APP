using Hub.Business.Reports;
using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.Reports;

public sealed class ReportExportProjectionTests
{
    [Fact]
    public void AggregatePreservesSelectionOrderAndNumericZeros()
    {
        var row = new ReportRow(null, "Sin ruta", Guid.NewGuid(), "Taller", Guid.NewGuid(), "Tipo", 0, 1, 2);
        var cells = ReportExportProjection.ActivityTracking(row, ["completed", "route", "assigned"]);
        Assert.Equal(new object[] { 2, "Sin ruta", 0 }, cells.Select(cell => cell.Value));
    }

    [Fact]
    public void RoutePreservesTextIdentificationStatesAndVisibleLabels()
    {
        var row = new StudentRouteProgressItem(Guid.NewGuid(), new("available", "Ana"), new("available", "00123"),
            new("missing"), new("unavailable"), new("available", "2025"), "Activo",
            new("available", "Ruta", Guid.NewGuid(), 2), new("available", 1, 2, 50), "green",
            new("available", "Ana"), new("available", "Pérez"), new("available", "ana@example.invalid"), new("available", "88889999"),
            new("available", "local-123"), new("available", "deal-123"), new("available", "contact-123"),
            new("available", "0"), new("available", "pipeline"));
        var cells = ReportExportProjection.StudentRouteProgress(row, ["identification", "specialty", "coordination", "route", "progress", "trackingStatus"]);
        Assert.Equal("00123", cells[0].Value);
        Assert.Equal("missing", cells[1].State);
        Assert.Equal("unavailable", cells[2].State);
        Assert.Equal("Ruta · v2", cells[3].Value);
        Assert.Equal("1/2 · 50 %", cells[4].Value);
        Assert.Equal("Adecuado", cells[5].Value);
        var extras = ReportExportProjection.StudentRouteProgress(row, ["firstName", "lastName", "email", "phone"]);
        Assert.Equal(new object[] { "Ana", "Pérez", "ana@example.invalid", "88889999" }, extras.Select(cell => cell.Value));
        var local = ReportExportProjection.StudentRouteProgress(row, ["localStudentId", "hubspotDealId", "hubspotContactId", "associationGeneration", "pipeline"]);
        Assert.Equal(new object[] { "local-123", "deal-123", "contact-123", "0", "pipeline" }, local.Select(cell => cell.Value));
    }

    [Fact]
    public void IndividualCombinesActivityResultModulesAndFieldsAsDisplayed()
    {
        var row = new StudentActivityResultsItem(Guid.NewGuid(), new("available", "Ana"), new("missing"), "Activo",
            new("available", "2025"), new("missing"), new("Taller", "Tipo"), new("none"),
            new("available", "approved"), new("available", "complete"), new("available", "completed"),
            new("available", "Aprobado"), new("available", [new("Módulo A", new("available", "Sí"))]),
            new("available", [new("Observación", true, new("missing"))]));
        var cells = ReportExportProjection.StudentActivityResults(row, ["activity", "result", "fields", "criterion", "activityCompletion"]);
        Assert.Equal("Taller\nTipo", cells[0].Value);
        Assert.Equal("Aprobado\nMódulo A: Sí", cells[1].Value);
        Assert.Equal("Observación (requerido): -", cells[2].Value);
        Assert.Equal("Aprobado", cells[3].Value);
        Assert.Equal("Sí", cells[4].Value);
    }

    [Fact]
    public void UnknownColumnIsRejected()
    {
        var row = new ReportRow(null, "Sin ruta", Guid.NewGuid(), "Taller", Guid.NewGuid(), "Tipo", 0, 0, 0);
        Assert.Throws<ArgumentException>(() => ReportExportProjection.ActivityTracking(row, ["secret"]));
    }
}
