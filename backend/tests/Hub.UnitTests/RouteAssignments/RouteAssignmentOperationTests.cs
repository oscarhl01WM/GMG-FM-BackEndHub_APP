using Hub.Models.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteAssignmentOperationTests
{
    [Fact]
    public void CreatesProcessingOperationWithOnePendingResultPerBusiness()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var operation = Create([first, second]);
        Assert.Equal(RouteAssignmentOperationStatus.Processing, operation.Status);
        Assert.Equal(new[] { first, second }, operation.Items.Select(x => x.StudentId));
        Assert.All(operation.Items, item => Assert.Equal(RouteAssignmentOperationItemStatus.Pending, item.Status));
        Assert.All(operation.Items, item => Assert.Equal(operation.Id, item.OperationId));
    }

    [Fact]
    public void CompletesOnlyAfterEveryBusinessHasAResultAndRejectsChangingOne()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var operation = Create([first, second]);
        operation.RecordResult(first, RouteAssignmentOperationItemStatus.Applied, "applied", "Asignada");
        Assert.Equal(RouteAssignmentOperationStatus.Processing, operation.Status);
        operation.RecordResult(second, RouteAssignmentOperationItemStatus.Skipped, "permission_denied", "Sin permiso");
        Assert.Equal(RouteAssignmentOperationStatus.Completed, operation.Status);
        Assert.Throws<InvalidOperationException>(() =>
            operation.RecordResult(first, RouteAssignmentOperationItemStatus.Failed, "error", "Error"));
        Assert.Equal(RouteAssignmentOperationItemStatus.Applied, operation.Items[0].Status);
    }

    [Fact]
    public void SameRecordedResultIsAnIdempotentNoOp()
    {
        var student = Guid.NewGuid();
        var operation = Create([student]);
        operation.RecordResult(student, RouteAssignmentOperationItemStatus.AlreadyAssigned, "already_assigned", "Ya asignada");
        operation.RecordResult(student, RouteAssignmentOperationItemStatus.AlreadyAssigned, "already_assigned", "Ya asignada");
        Assert.Equal(RouteAssignmentOperationStatus.Completed, operation.Status);
        Assert.Single(operation.Items);
    }

    [Fact]
    public void RejectsInvalidIdentityDuplicateBusinessesOrResultOutsideSelection()
    {
        var student = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => Create([student, student]));
        Assert.Throws<ArgumentException>(() => Create([]));
        Assert.Throws<ArgumentException>(() => new RouteAssignmentOperation(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), "key", "fingerprint", [student]));
        var operation = Create([student]);
        Assert.Throws<ArgumentException>(() => operation.RecordResult(Guid.NewGuid(), RouteAssignmentOperationItemStatus.Applied, "applied", "Asignada"));
        Assert.Throws<ArgumentException>(() => operation.RecordResult(student, RouteAssignmentOperationItemStatus.Pending, "pending", "Pendiente"));
        Assert.Equal(RouteAssignmentOperationStatus.Processing, operation.Status);
    }

    [Fact]
    public void DeterminesWhetherExistingKeyBelongsToTheSameRequest()
    {
        var operation = Create([Guid.NewGuid()]);
        Assert.True(operation.Matches(operation.ActorId, operation.PreviewId, operation.IdempotencyKey, operation.RequestFingerprint));
        Assert.False(operation.Matches(Guid.NewGuid(), operation.PreviewId, operation.IdempotencyKey, operation.RequestFingerprint));
        Assert.False(operation.Matches(operation.ActorId, Guid.NewGuid(), operation.IdempotencyKey, operation.RequestFingerprint));
        Assert.False(operation.Matches(operation.ActorId, operation.PreviewId, operation.IdempotencyKey, "different"));
    }

    private static RouteAssignmentOperation Create(IReadOnlyCollection<Guid> students) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "request-key", "request-fingerprint", students);
}
