namespace Hub.Business.Reports;

/// <summary>Catálogo cerrado: los identificadores nunca se interpretan como nombres de propiedad.</summary>
public sealed class ReportColumnCatalog
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<ReportColumn>> Reports =
        new Dictionary<string, IReadOnlyList<ReportColumn>>(StringComparer.Ordinal)
        {
            ["student-route-progress"] =
            [
                Column("student", "Estudiante"), Column("identification", "Identificación"),
                Column("specialty", "Especialidad"), Column("coordination", "Coordinación"),
                Column("period", "Período de permanencia"), Column("businessState", "Estado del negocio"),
                Column("route", "Ruta"), Column("progress", "Avance"), Column("trackingStatus", "Estado de seguimiento"),
                Extra("firstName", "Nombre"), Extra("lastName", "Apellidos"), Extra("email", "Correo"), Extra("phone", "Teléfono"),
                Extra("localStudentId", "ID de estudiante"), Extra("hubspotDealId", "ID de negocio en HubSpot"), Extra("hubspotContactId", "ID de contacto en HubSpot"), Extra("associationGeneration", "Generación de asociación"), Extra("pipeline", "Pipeline"), Extra("technicalSpecialty", "Especialidad técnica"), Extra("hubspotSpecialty", "Especialidad de HubSpot"), Extra("archived", "Archivado")
            ],
            ["activity-tracking"] =
            [
                Column("route", "Ruta"), Column("activity", "Actividad"), Column("activityType", "Tipo de actividad"),
                Column("assigned", "Asignados", "number"), Column("inProgress", "En curso", "number"),
                Column("completed", "Completados", "number")
            ],
            ["student-activity-results"] =
            [
                Column("student", "Estudiante"), Column("identification", "Cédula"), Column("period", "Período"),
                Column("businessState", "Estado del negocio"), Column("coordination", "Coordinación"),
                Column("activity", "Actividad"), Column("criterion", "Criterio"), Column("route", "Ruta"),
                Column("result", "Resultado"), Column("capture", "Captura"),
                Column("activityCompletion", "Actividad completada"), Column("fields", "Campos especiales"),
                Extra("firstName", "Nombre"), Extra("lastName", "Apellidos"), Extra("email", "Correo"), Extra("phone", "Teléfono"),
                Extra("localStudentId", "ID de estudiante"), Extra("hubspotDealId", "ID de negocio en HubSpot"), Extra("hubspotContactId", "ID de contacto en HubSpot"), Extra("associationGeneration", "Generación de asociación"), Extra("pipeline", "Pipeline"), Extra("technicalSpecialty", "Especialidad técnica"), Extra("hubspotSpecialty", "Especialidad de HubSpot"), Extra("archived", "Archivado")
            ]
        };

    private static ReportColumn Column(string id, string label, string type = "text") =>
        new(id, label, true, type, 120);

    private static ReportColumn Extra(string id, string label) => new(id, label, false, "text", 120);

    internal IReadOnlyList<ReportColumn> Get(string report)
    {
        if (report is null || !Reports.TryGetValue(report, out var columns))
            throw new ArgumentException("Reporte inválido.", nameof(report));
        return columns;
    }

    /// <summary>Filtra el catálogo con la lista de permisos determinada por el llamador autorizado.</summary>
    public IReadOnlyList<ReportColumn> Get(string report, IReadOnlySet<string> authorizedIds)
    {
        ArgumentNullException.ThrowIfNull(authorizedIds);
        return Get(report).Where(column => authorizedIds.Contains(column.Id)).ToArray();
    }

    public IReadOnlyList<ReportColumn> Select(string report, IReadOnlyList<string> ids,
        IReadOnlySet<string> authorizedIds)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(authorizedIds);
        var columns = Get(report);
        if (ids.Count == 0 || ids.Any(string.IsNullOrWhiteSpace) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            throw new ArgumentException("Columnas inválidas.", nameof(ids));

        var available = columns.ToDictionary(column => column.Id, StringComparer.Ordinal);
        var result = new List<ReportColumn>(ids.Count);
        foreach (var id in ids)
        {
            if (!available.TryGetValue(id, out var column) || !authorizedIds.Contains(id))
                throw new ArgumentException("Columnas inválidas.", nameof(ids));
            result.Add(column);
        }
        return result;
    }
}
