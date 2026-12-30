using System.Text.Json;
using System.Text.Json.Nodes;
using Hub.Business.Activities;
using Hub.Models.RouteAssignments;

namespace Hub.Business.RouteAssignments;

public sealed class ActivitySnapshotException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>Crea una asignación nueva con una copia de la configuración válida de la actividad.</summary>
/// <remarks>El llamador debe consultar y proteger la actividad y sus asignaciones dentro de la transacción acordada.</remarks>
public sealed class ActivityAssignmentSnapshotFactory
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ActivityAssignment Create(Guid assignmentId, Guid studentId, Guid actorId, ActivityDetail activity,
        string expectedRevision, DateTimeOffset assignedAtUtc)
    {
        if (activity is null || activity.Id == Guid.Empty || activity.TypeId == Guid.Empty ||
            string.IsNullOrWhiteSpace(expectedRevision) || string.IsNullOrWhiteSpace(activity.Version))
            throw new ActivitySnapshotException("catalog_unavailable");
        if (!string.Equals(activity.Version, expectedRevision, StringComparison.Ordinal))
            throw new ActivitySnapshotException("catalog_changed");
        if (!activity.AvailableForSelection) throw new ActivitySnapshotException("route_activity_hidden");
        if (activity.Criteria is null || activity.SpecialProperties is null || activity.ActivityTemplate is null ||
            !string.Equals(activity.ConfigurationStatus, "ready", StringComparison.Ordinal))
            throw new ActivitySnapshotException("activity_configuration_invalid");

        string criterion;
        string template;
        try
        {
            // Validar exactamente los valores serializados que se guardarán en la asignación.
            criterion = JsonSerializer.Serialize(activity.Criteria, JsonOptions);
            template = SerializeTemplate(activity.ActivityTemplate, activity.PrincipalSource);
            var properties = JsonSerializer.Serialize(activity.SpecialProperties, JsonOptions);
            var capturedCriteria = JsonSerializer.Deserialize<List<ActivityCriterion>>(criterion, JsonOptions);
            var capturedTemplate = ActivityTemplateRules.Read(template);
            if (capturedCriteria is not { Count: 1 } || capturedTemplate.SpecialProperties is null ||
                capturedTemplate.SpecialProperties.Any(x => x is null) ||
                !ActivityTemplateRules.IsValid(capturedTemplate, capturedCriteria[0], properties))
                throw new ActivitySnapshotException("activity_configuration_invalid");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        { throw new ActivitySnapshotException("activity_configuration_invalid"); }
        return new ActivityAssignment(assignmentId, studentId, activity.Id, actorId, assignedAtUtc, criterion, template);
    }

    /// <summary>Conserva la plantilla y el origen CRM en la representación usada al validar y guardar.</summary>
    public static string SerializeTemplate(ActivityTemplateView template, ActivityPrincipalSource? source)
    {
        ArgumentNullException.ThrowIfNull(template);
        var serialized = JsonSerializer.Serialize(template, JsonOptions);
        if (source is null) return serialized;
        var snapshot = JsonNode.Parse(serialized) as JsonObject ?? throw new InvalidOperationException("Plantilla inválida.");
        snapshot["principalSource"] = JsonSerializer.SerializeToNode(source, JsonOptions);
        return snapshot.ToJsonString();
    }
}
