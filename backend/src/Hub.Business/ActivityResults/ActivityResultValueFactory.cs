namespace Hub.Business.ActivityResults;

/// <summary>Construye valores ausentes identificados por el snapshot completo.</summary>
public static class ActivityResultValueFactory
{
    public static ActivityResultValues Empty(AssignmentResultConfiguration configuration) => new(null,
        configuration.Template.Modules.Select(module => new ActivityModuleValue(module.Id, null)).ToArray(),
        configuration.Template.SpecialProperties.Select(field => new ActivityFieldValue(field.Id, null))
            .Concat(configuration.Template.LocalFields.Select(field => new ActivityFieldValue(field.Id, null))).ToArray());
}