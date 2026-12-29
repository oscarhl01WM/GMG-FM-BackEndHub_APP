using Hub.Business.RouteAssignments;
using Hub.Repositories.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentOperationQueryTests
{
    [Fact]
    public async Task ReadsThroughAuthorizedProcessorWithActorAndOperationIdentity()
    {
        var actor = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var student = Guid.NewGuid();
        var processor = new Processor(new(operation, "completed", [new(student, "applied", "applied", "Asignada")]));
        var result = await new SqlRouteAssignmentOperationQuery([processor]).FindAsync(actor, operation, default);
        Assert.Equal(actor, processor.Actor);
        Assert.Equal(operation, processor.Operation);
        Assert.Equal("ok", result.Code);
        Assert.Equal(operation, result.Operation!.OperationId);
        Assert.Equal("completed", result.Operation.Status);
        var item = Assert.Single(result.Operation.Items);
        Assert.Equal(student, item.StudentId);
        Assert.Equal("applied", item.Status);
        Assert.Equal("Asignada", item.Message);
    }

    [Theory]
    [InlineData("not_found")]
    [InlineData("permission_denied")]
    public async Task PropagatesAuthorizationAndOwnershipFailuresWithoutResults(string code)
    {
        var processor = new Processor(new(null, code, []));
        var result = await new SqlRouteAssignmentOperationQuery([processor]).FindAsync(Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.Equal(code, result.Code);
        Assert.Null(result.Operation);
    }

    [Fact]
    public async Task RejectsResultsForAnotherOperationOrWithMissingItemStatus()
    {
        var operation = Guid.NewGuid();
        var processor = new Processor(new(Guid.NewGuid(), "completed", []));
        var query = new SqlRouteAssignmentOperationQuery([processor]);
        Assert.Equal("operation_unavailable", (await query.FindAsync(Guid.NewGuid(), operation, default)).Code);
        processor.Result = new(operation, "completed", [new(Guid.NewGuid(), "applied")]);
        Assert.Equal("operation_unavailable", (await query.FindAsync(Guid.NewGuid(), operation, default)).Code);
    }

    [Fact]
    public async Task RequiresValidIdentityAndExactlyOneProcessor()
    {
        var query = new SqlRouteAssignmentOperationQuery([]);
        Assert.Equal("invalid_input", (await query.FindAsync(Guid.Empty, Guid.NewGuid(), default)).Code);
        Assert.Equal("operation_unavailable", (await query.FindAsync(Guid.NewGuid(), Guid.NewGuid(), default)).Code);
    }

    private sealed class Processor(BatchRouteResult result) : IBatchRouteAssignmentProcessor
    {
        public BatchRouteResult Result { get; set; } = result;
        public Guid Actor { get; private set; }
        public Guid Operation { get; private set; }
        public Task<BatchRouteResult> GetResultAsync(Guid actorId, Guid operationId, CancellationToken cancellationToken)
        {
            Actor = actorId;
            Operation = operationId;
            return Task.FromResult(Result);
        }
        public Task<BatchRouteStart> StartAsync(BatchRouteConfirmationRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<BatchRouteStep> ProcessBusinessAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordFailureAsync(Guid actorId, Guid operationId, Guid studentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
