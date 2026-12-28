using Hub.Business.ActivityTypes;

namespace Hub.Business.Activities;

/// <summary>Proyección de lectura del catálogo; no expone entidades persistidas.</summary>
public sealed record ActivityListItem(
    Guid Id,
    Guid TypeId,
    string TypeName,
    string Name,
    bool AvailableForSelection,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    Guid? LastEditedBy,
    DateTimeOffset? LastEditedAt);

/// <summary>Estado de una lectura de opciones de una propiedad principal.</summary>
public enum ActivitySourceReadStatus
{
    Available,
    NoOptions,
    NotFound,
    Unsupported,
    InvalidResponse,
    InvalidInput,
    Unavailable,
    TypeChanged
}

/// <summary>Opción de origen validada antes de reconciliarse.</summary>
public sealed record ActivitySourceOption(string Value, string Label, bool Hidden);

/// <summary>Una lista vacía válida se distingue de una propiedad sin opciones o de un fallo.</summary>
public sealed record ActivitySourceReadResult(
    ActivitySourceReadStatus Status,
    IReadOnlyList<ActivitySourceOption>? Options);

/// <summary>Error sanitizado de sincronización para un tipo concreto.</summary>
public sealed record ActivitySynchronizationError(Guid TypeId, string Code, string Message, string? TypeName = null);

/// <summary>Resumen de un intento manual, sin respuestas ni credenciales del proveedor.</summary>
public sealed record ActivitySynchronizationResult(
    string Status,
    int ProcessedTypes,
    int UpdatedTypes,
    int FailedTypes,
    IReadOnlyList<ActivitySynchronizationError> Errors);


/// <summary>Configuración actual de una actividad sin exponer entidades de base de datos.</summary>
public sealed record ActivityDetail(Guid Id, Guid TypeId, string TypeName, string Name,
    bool AvailableForSelection, IReadOnlyList<SpecialPropertyView> SpecialProperties, IReadOnlyList<ActivityCriterion> Criteria,
    string? CompanyInternalName, string Version, Guid CreatedBy, DateTimeOffset CreatedAt,
    Guid? LastEditedBy, DateTimeOffset? LastEditedAt);

public enum ActivityConfigurationWriteResult { Saved, NotFound, Invalid, Conflict }
