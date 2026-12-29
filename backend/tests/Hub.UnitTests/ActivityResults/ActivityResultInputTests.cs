using System.Text.Json;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultInputTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("{\"version\":\"none\",\"values\":{\"modules\":[],\"fields\":[]},\"correctionConfirmed\":false}")]
    [InlineData("{\"version\":\"none\",\"values\":{\"criterionValue\":null,\"modules\":[],\"fields\":[{\"fieldId\":\"11111111-1111-1111-1111-111111111111\"}]},\"correctionConfirmed\":false}")]
    public void RejectsMissingPropertiesRatherThanTreatingThemAsNull(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActivityResultProposal>(json, Options));
    }
    [Theory]
    [InlineData("{\"version\":\"none\",\"values\":{\"criterionValue\":null,\"modules\":[],\"fields\":[]},\"correctionConfirmed\":false,\"synced\":true}")]
    [InlineData("{\"version\":\"none\",\"values\":{\"criterionValue\":null,\"modules\":[],\"fields\":[],\"protectedFieldIds\":[]},\"correctionConfirmed\":false}")]
    public void RejectsClaimsOfSyncOrProtectedFieldsInClientInput(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ActivityResultProposal>(json, Options));
    }
}