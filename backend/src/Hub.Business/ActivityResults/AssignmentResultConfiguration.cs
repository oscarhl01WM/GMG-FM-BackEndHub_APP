using System.Text.Json;
using Hub.Business.Activities;

namespace Hub.Business.ActivityResults;

/// <summary>Configuración inmutable copiada al asignar una actividad.</summary>
public sealed record AssignmentResultConfiguration(ActivityCriterion Criterion, ActivityTemplateView Template)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Asocia el snapshot al negocio y evita mutaciones sobre asignaciones retiradas.</summary>
    public static AssignmentResultConfiguration Read(Hub.Models.RouteAssignments.ActivityAssignment assignment,
        Guid studentId, bool forMutation)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (studentId == Guid.Empty || assignment.StudentId != studentId || assignment.Id == Guid.Empty || assignment.ActivityId == Guid.Empty)
            throw new InvalidOperationException("La asignación no corresponde al negocio.");
        if (assignment.Status is not (Hub.Models.RouteAssignments.ActivityAssignmentStatus.Active or Hub.Models.RouteAssignments.ActivityAssignmentStatus.Retired) ||
            (forMutation && assignment.Status != Hub.Models.RouteAssignments.ActivityAssignmentStatus.Active))
            throw new InvalidOperationException("El estado de la asignación no permite esta operación.");
        return Read(assignment.CriterionSnapshot, assignment.TemplateSnapshot);
    }
    /// <summary>Lee y valida las instantáneas sin consultar la configuración actual del catálogo.</summary>
    public static AssignmentResultConfiguration Read(string criterionSnapshot, string templateSnapshot)
    {
        try
        {
            var criteria = JsonSerializer.Deserialize<List<ActivityCriterion>>(criterionSnapshot, Options);
            if (criteria is not { Count: 1 } || !ActivityCriteriaRules.IsValidForActivity(criteria[0]))
                throw new InvalidOperationException("El criterio de la asignación no es válido.");
            using var document = JsonDocument.Parse(templateSnapshot);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("specialProperties", out var properties) ||
                properties.ValueKind != JsonValueKind.Array || !root.TryGetProperty("localFields", out var localFields) ||
                localFields.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("La plantilla de la asignación no es válida.");
            foreach (var item in properties.EnumerateArray().Concat(localFields.EnumerateArray()))
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("isRequiredForCompletion", out var required) ||
                    required.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException("Falta la obligatoriedad de un campo en la asignación.");
            var template = ActivityTemplateRules.Read(templateSnapshot);
            if (!ActivityTemplateRules.IsValid(template, criteria[0], properties.GetRawText()))
                throw new InvalidOperationException("La plantilla de la asignación no es válida.");
            return new(criteria[0], template);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("La configuración de la asignación no es válida.", ex);
        }
    }
}
