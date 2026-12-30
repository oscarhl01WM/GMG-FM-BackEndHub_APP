using System.Text.Json;
using Hub.Business.Activities;

namespace Hub.Business.ActivityTracking;

public sealed record TrackingFieldDefinition(Guid Id, string Name);
public sealed record TrackingTemplate(bool Available, IReadOnlyList<TrackingFieldDefinition> Fields);

/// <summary>Interpreta la plantilla capturada sin sustituir datos históricos por valores actuales.</summary>
public static class ActivityTrackingProjection
{
    public static TrackingTemplate ReadTemplate(string snapshot)
    {
        try
        {
            var template = ActivityTemplateRules.Read(snapshot);
            if (template.SchemaVersion != 1 || template.SpecialProperties is null || template.LocalFields is null || template.Modules is null)
                return new(false, []);
            var fields = template.SpecialProperties.Select(x => new TrackingFieldDefinition(x.Id, x.Name))
                .Concat(template.LocalFields.Select(x => new TrackingFieldDefinition(x.Id, x.Name))).ToArray();
            if (fields.Any(x => string.IsNullOrWhiteSpace(x.Name)) ||
                fields.Where(x => x.Id != Guid.Empty).GroupBy(x => x.Id).Any(x => x.Count() > 1))
                return new(false, []);
            return new(true, fields);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or NullReferenceException)
        { return new(false, []); }
    }

    public static TrackingSpecialFields Fields(Guid assignmentId, TrackingTemplate template, TrackingResults results)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(results);
        if (!template.Available) return new("unavailable", []);
        var fields = template.Fields.Select(field =>
        {
            var key = new TrackingFieldKey(assignmentId, field.Id);
            var value = field.Id != Guid.Empty && results.Fields.TryGetValue(key, out var found) ? found : new("unavailable");
            return value.State switch
            {
                "available" when value.Display is not null => new TrackingSpecialField(field.Name, "available", value.Display),
                "missing" => new TrackingSpecialField(field.Name, "missing"),
                _ => new TrackingSpecialField(field.Name, "unavailable")
            };
        }).ToArray();
        return new("available", fields);
    }

    public static TrackingEvaluation Evaluation(Guid assignmentId, TrackingResults results)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (!results.Evaluations.TryGetValue(assignmentId, out var evaluation))
            return new(new("unavailable"), new("unavailable"));
        var state = evaluation.ActivityState.State == "available" &&
                    evaluation.ActivityState.Value is "pending" or "in_progress" or "approved" or "failed"
            ? evaluation.ActivityState : new("unavailable");
        var result = evaluation.Result.State switch
        {
            "available" when evaluation.Result.Display is not null => evaluation.Result,
            "missing" => new TrackingValue("missing"),
            _ => new TrackingValue("unavailable")
        };
        return new(state, result);
    }
}
