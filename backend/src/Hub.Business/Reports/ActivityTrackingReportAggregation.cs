namespace Hub.Business.Reports;

public sealed record ReportAggregation(IReadOnlyList<ReportRow> Rows, bool Partial);

/// <summary>Combina identidades de ruta y actividad sin publicar información individual.</summary>
public static class ActivityTrackingReportAggregation
{
    private const string DirectName = "Sin ruta · directa";

    public static ReportAggregation Build(ActivityTrackingReportSnapshot snapshot, IReadOnlySet<Guid>? selectedBusinesses = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var versions = snapshot.Versions.ToDictionary(version => version.VersionId);
        var names = snapshot.Versions.GroupBy(version => version.RouteId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(version => version.Number)
                .ThenBy(version => version.VersionId).First().Name);
        var rows = new Dictionary<(Guid? RouteId, Guid ActivityId), ReportRow>();
        var partial = false;

        void AddRow(Guid? route, Guid activity, string name, Guid type, string typeName)
        {
            var key = (route, activity);
            if (rows.TryGetValue(key, out var previous))
            {
                if (previous.ActivityTypeId != type) partial = true;
                return;
            }
            rows.Add(key, new(route, route is { } id ? names[id] : DirectName,
                activity, name, type, typeName, 0, 0, 0));
        }

        foreach (var item in snapshot.RouteActivities)
        {
            if (!versions.TryGetValue(item.VersionId, out var version)) { partial = true; continue; }
            AddRow(version.RouteId, item.ActivityId, item.ActivityName, item.ActivityTypeId, item.ActivityTypeName);
        }
        foreach (var group in snapshot.Assignments.GroupBy(item => item.AssignmentId))
        {
            var distinct = group.Distinct().ToArray();
            if (distinct.Length != 1 || group.Key == Guid.Empty) { partial = true; continue; }
            var item = distinct[0];
            Guid? route = null;
            if (item.RouteVersionId is { } versionId)
            {
                if (!versions.TryGetValue(versionId, out var version)) { partial = true; continue; }
                route = version.RouteId;
            }
            AddRow(route, item.ActivityId, item.ActivityName, item.ActivityTypeId, item.ActivityTypeName);
            if (selectedBusinesses is not null && !selectedBusinesses.Contains(item.BusinessId)) continue;
            var complete = ActivityTrackingReportEvaluation.Evaluate(item.CriterionSnapshot, item.TemplateSnapshot, item.ResultValues);
            if (complete is null) { partial = true; continue; }
            var key = (route, item.ActivityId);
            var row = rows[key];
            rows[key] = row with { Assigned = checked(row.Assigned + 1),
                InProgress = checked(row.InProgress + (complete.Value ? 0 : 1)),
                Completed = checked(row.Completed + (complete.Value ? 1 : 0)) };
        }
        return new(rows.Values.OrderBy(row => row.RouteName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.ActivityName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.ActivityTypeName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.RouteId).ThenBy(row => row.ActivityId).ToArray(), partial);
    }
}
