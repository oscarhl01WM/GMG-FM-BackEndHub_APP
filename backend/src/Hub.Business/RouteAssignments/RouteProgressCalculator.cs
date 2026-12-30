namespace Hub.Business.RouteAssignments;

/// <summary>Resultado evaluado de una asignación vinculada a una unidad.</summary>
public sealed record RouteUnitResult(string CriterionState, bool HasCapturedValue, bool Available = true);
public sealed record RouteProgressInput(string Status, IReadOnlyList<RouteUnitResult?> Units);
public sealed record RouteProgressValue(string Status, int? Completed, int? Total, decimal? Percentage);
public sealed record CurrentRouteValue(string Status, string? Name, Guid? VersionId = null, int? VersionNumber = null);
public sealed record RouteProgressSummary(RouteProgressValue RouteProgress, string TrackingStatus, CurrentRouteValue? CurrentRoute = null);

/// <summary>Calcula indicadores de una ruta sin utilizar el estado de sincronización.</summary>
public static class RouteProgressCalculator
{
    /// <summary>Conserva las unidades pendientes y cuenta únicamente resultados evaluables.</summary>
    public static RouteProgressSummary Calculate(RouteProgressInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Units);
        if (input.Status == "no_route") return new(new("no_route", null, null, 0), "no_route");
        if (input.Status != "available" || input.Units.Count == 0 ||
            input.Units.Any(unit => unit is not null && (!unit.Available ||
                unit.CriterionState is not ("passed" or "failed" or "pending" or "in_progress"))))
            return Unavailable();

        var completed = input.Units.Count(unit => unit?.CriterionState == "passed");
        var failed = input.Units.Count(unit => unit?.CriterionState == "failed");
        var evaluated = completed + failed;
        var percent = decimal.Round(completed * 100m / input.Units.Count, 2, MidpointRounding.AwayFromZero);
        string status;
        if (evaluated == 0)
            status = input.Units.Any(unit => unit?.HasCapturedValue == true) ? "insufficient_results" : "no_results";
        else if ((long)failed * 100 <= (long)evaluated * 10) status = "green";
        else if ((long)failed * 100 <= (long)evaluated * 30) status = "yellow";
        else if ((long)failed * 100 <= (long)evaluated * 60) status = "orange";
        else status = "red";
        return new(new("available", completed, input.Units.Count, percent), status);
    }

    /// <summary>Compara el intervalo inclusivo con la fracción exacta y representa la indisponibilidad con null.</summary>
    public static bool? MatchesProgress(RouteProgressValue progress, decimal? minimum, decimal? maximum)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (progress.Status == "no_route") return (minimum is null || minimum <= 0) && (maximum is null || maximum >= 0);
        if (progress.Status != "available" || progress.Completed is not int completed ||
            progress.Total is not int total || total <= 0 || completed < 0 || completed > total) return null;
        return (minimum is null || completed * 100m >= minimum * total) &&
            (maximum is null || completed * 100m <= maximum * total);
    }

    private static RouteProgressSummary Unavailable() => new(new("unavailable", null, null, null), "unavailable");
}
