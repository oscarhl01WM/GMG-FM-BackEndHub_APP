using System.Text.Json;

namespace Hub.Business.ActivityResults;

/// <summary>Proyección limitada a calificaciones; no contiene valores de propiedades capturadas.</summary>
public sealed record GradeHistoryItem(Guid RevisionId, Guid ActorId, string ActorLabel, DateTimeOffset CreatedAt,
    decimal? Grade, IReadOnlyList<GradeHistoryModule> Modules);
public sealed record GradeHistoryModule(Guid ModuleId, string Name, decimal? Grade);

public static class GradeHistoryProjection
{
    public static GradeHistoryItem Create(AssignmentResultConfiguration configuration, Guid revisionId, Guid actorId,
        DateTimeOffset createdAt, ActivityResultValues values, string? actorLabel = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(values);
        if (revisionId == Guid.Empty || actorId == Guid.Empty || createdAt == default || values.Modules is null)
            throw new InvalidOperationException("La revisión de calificaciones no es válida.");
        decimal? grade = configuration.Criterion.Kind == "minimumGrade" ? ReadGrade(values.CriterionValue) : null;
        var modules = new List<GradeHistoryModule>();
        if (configuration.Criterion.Kind == "modules")
        {
            var entries = values.Modules.ToDictionary(item => item.ModuleId);
            if (entries.Count != configuration.Template.Modules.Count ||
                configuration.Template.Modules.Any(module => !entries.ContainsKey(module.Id)))
                throw new InvalidOperationException("Los módulos de la revisión no coinciden con la asignación.");
            foreach (var module in configuration.Template.Modules.Where(module => module.Criterion?.Kind == "minimumGrade"))
                modules.Add(new(module.Id, module.Name, ReadGrade(entries[module.Id].Value)));
        }
        return new(revisionId, actorId, string.IsNullOrWhiteSpace(actorLabel) ? "Usuario" : actorLabel, createdAt.ToUniversalTime(), grade, modules);
    }

    private static decimal? ReadGrade(JsonElement? value)
    {
        if (value is null || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        if (!ActivityResultValueRules.IsValidGrade(value.Value)) throw new InvalidOperationException("La calificación histórica no es válida.");
        return value.Value.GetDecimal();
    }
}
public sealed record GradeHistoryPage(IReadOnlyList<GradeHistoryItem> Items, int Offset, int Limit, bool HasMore);
public sealed record GradeHistoryQueryResult(string Code, GradeHistoryPage? Page = null);

/// <summary>Consulta autorizada y paginada de notas anteriores, sin otros valores capturados.</summary>
public interface IGradeHistoryQuery
{
    Task<GradeHistoryQueryResult> FindAsync(Guid actorId, Guid assignmentId, int offset, int limit, CancellationToken cancellationToken);
}