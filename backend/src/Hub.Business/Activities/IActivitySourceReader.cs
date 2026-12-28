namespace Hub.Business.Activities;

/// <summary>Lee metadatos de origen sin permitir escrituras al proveedor.</summary>
public interface IActivitySourceReader
{
    Task<ActivitySourceReadResult> ReadAsync(
        string internalName,
        string expectedPropertyType,
        CancellationToken cancellationToken);
}
