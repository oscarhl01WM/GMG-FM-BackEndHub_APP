namespace Hub.Business.Students;

/// <summary>Clasifica fallos CRM sin conservar cuerpos remotos ni datos personales.</summary>
public static class StudentCrmFailure
{
    private const string CategoryKey = "StudentCrmFailureCategory";

    public static InvalidOperationException Create(string category)
    {
        var error = new InvalidOperationException("No fue posible consultar HubSpot.");
        error.Data[CategoryKey] = category is "rate_limited" or "invalid_response" ? category : "unavailable";
        return error;
    }

    public static string Category(Exception error) => (error.Data[CategoryKey] as string) switch
    {
        "rate_limited" => "rate_limited",
        "invalid_response" => "invalid_response",
        _ => "unavailable"
    };
}
