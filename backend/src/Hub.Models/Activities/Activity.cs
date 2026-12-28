namespace Hub.Models.Activities;

/// <summary>Datos de origen y trazabilidad mínima de una actividad del catálogo.</summary>
/// <remarks>La configuración local se modelará cuando se resuelvan sus reglas y no forma parte de esta proyección.</remarks>
public sealed record Activity(
    Guid Id,
    Guid TypeId,
    string SourceValue,
    string Name,
    bool AvailableForSelection,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    Guid? LastEditedBy,
    DateTimeOffset? LastEditedAt);
