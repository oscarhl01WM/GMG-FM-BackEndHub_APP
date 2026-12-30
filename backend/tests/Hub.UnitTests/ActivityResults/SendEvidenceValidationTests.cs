using System.Text.Json;
using Hub.Business.ActivityResults;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Persistence;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class SendEvidenceValidationTests
{
    [Fact]
    public void PresenceEvidenceMustCoverEveryVerifiedLinkedField()
    {
        var id = Guid.NewGuid(); var operation = Guid.NewGuid(); var assignment = Guid.NewGuid(); var version = Guid.NewGuid();
        var fields = new[] { new PreparedSendField(null, "principal", "multiSelect", true, JsonSerializer.SerializeToElement(new[] { "a" })),
            new PreparedSendField(id, "campo", "multiSelect", false, JsonSerializer.SerializeToElement(new[] { "b" })) };
        var request = new ActivitySendRequestRow { OperationId = operation, AssignmentId = assignment, ResultVersion = version,
            State = "already_present", FrozenFields = JsonSerializer.Serialize(fields, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        var evidence = new ActivitySendEvidenceRow { OperationId = operation, AssignmentId = assignment, ResultVersion = version,
            Kind = "already_present", FieldIdsJson = JsonSerializer.Serialize(new[] { id }), RecordedAtUtc = DateTimeOffset.UtcNow };
        Assert.Equal(new[] { id }, ActivitySendEvidenceValidation.ReadFieldIds(request, evidence));
        evidence.FieldIdsJson = "[]";
        Assert.Null(ActivitySendEvidenceValidation.ReadFieldIds(request, evidence));
        evidence.FieldIdsJson = JsonSerializer.Serialize(new[] { Guid.NewGuid() });
        Assert.Null(ActivitySendEvidenceValidation.ReadFieldIds(request, evidence));
    }

    [Fact]
    public void ConfirmedEvidenceCanIncludeOnlyFieldsThatWereActuallyInTheRequest()
    {
        var id = Guid.NewGuid(); var operation = Guid.NewGuid(); var assignment = Guid.NewGuid(); var version = Guid.NewGuid();
        var fields = new[] { new PreparedSendField(null, "principal", "select", true, JsonSerializer.SerializeToElement("a")),
            new PreparedSendField(id, "campo", "text", false, JsonSerializer.SerializeToElement("valor")) };
        var request = new ActivitySendRequestRow { OperationId = operation, AssignmentId = assignment, ResultVersion = version,
            State = "confirmed", FrozenFields = JsonSerializer.Serialize(fields, new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        var evidence = new ActivitySendEvidenceRow { OperationId = operation, AssignmentId = assignment, ResultVersion = version,
            Kind = "confirmed", FieldIdsJson = "[]", RecordedAtUtc = DateTimeOffset.UtcNow };
        Assert.Empty(ActivitySendEvidenceValidation.ReadFieldIds(request, evidence)!);
        evidence.FieldIdsJson = JsonSerializer.Serialize(new[] { Guid.NewGuid() });
        Assert.Null(ActivitySendEvidenceValidation.ReadFieldIds(request, evidence));
        evidence.FieldIdsJson = "[]"; evidence.ResultVersion = Guid.NewGuid();
        Assert.Null(ActivitySendEvidenceValidation.ReadFieldIds(request, evidence));
    }
}
