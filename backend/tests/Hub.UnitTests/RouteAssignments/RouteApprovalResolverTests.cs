using Hub.Business.RouteAssignments;
using Xunit;

namespace Hub.UnitTests.RouteAssignments;

public sealed class RouteApprovalResolverTests
{
    private readonly Guid student = Guid.NewGuid(), type = Guid.NewGuid(), concrete = Guid.NewGuid(), other = Guid.NewGuid();

    [Fact]
    public async Task DoesNotRequireApprovalForConcreteOrExcludedActivities()
    {
        var result = await RouteApprovalResolver.ResolveAsync(student, [Unit()], [Requirement()],
            [Candidate(concrete), Candidate(other)], [other], [], default);
        Assert.All(result, x => Assert.Null(x.Approval));
    }

    [Fact]
    public async Task MissingOrIncompleteProviderFailsClosedForEligibleCandidate()
    {
        var candidate = Candidate(other);
        var missing = await Assert.ThrowsAsync<RouteMatchingException>(() => RouteApprovalResolver.ResolveAsync(
            student, [Unit()], [Requirement()], [candidate], [], [], default));
        Assert.Equal("approval_unavailable", missing.Code);
        var incomplete = await Assert.ThrowsAsync<RouteMatchingException>(() => RouteApprovalResolver.ResolveAsync(
            student, [Unit()], [Requirement()], [candidate], [], [new Source([])], default));
        Assert.Equal("approval_unavailable", incomplete.Code);
    }

    [Fact]
    public async Task AttachesAuthoritativeApprovalOnlyToEligibleAssignments()
    {
        var concreteCandidate = Candidate(concrete); var eligible = Candidate(other);
        var source = new Source([new(eligible.AssignmentId, true, "revision")]);
        var result = await RouteApprovalResolver.ResolveAsync(student, [Unit()], [Requirement()],
            [concreteCandidate, eligible], [], [source], default);
        Assert.Equal(eligible.AssignmentId, Assert.Single(source.Requested));
        Assert.Null(result.Single(x => x.AssignmentId == concreteCandidate.AssignmentId).Approval);
        Assert.True(result.Single(x => x.AssignmentId == eligible.AssignmentId).Approval!.IsApproved);
    }

    [Fact]
    public async Task RejectsForeignOrDuplicatedApprovalResults()
    {
        var first = Candidate(other);
        var second = Candidate(Guid.NewGuid());
        foreach (var states in new IReadOnlyList<ActivityResultStatus>[]
        {
            [new(first.AssignmentId, true, "a"), new(first.AssignmentId, false, "b")],
            [new(first.AssignmentId, true, "a"), new(Guid.NewGuid(), false, "b")],
            [new(first.AssignmentId, true, ""), new(second.AssignmentId, false, "b")]
        })
        {
            var error = await Assert.ThrowsAsync<RouteMatchingException>(() => RouteApprovalResolver.ResolveAsync(
                student, [], [Requirement()], [first, second], [], [new Source(states)], default));
            Assert.Equal("approval_unavailable", error.Code);
        }
    }

    [Fact]
    public async Task ApprovalReadFailureFailsClosedAndCancellationPropagates()
    {
        var candidate = Candidate(other);
        var error = await Assert.ThrowsAsync<RouteMatchingException>(() => RouteApprovalResolver.ResolveAsync(
            student, [], [Requirement()], [candidate], [], [new FailingSource(new InvalidOperationException("private"))], default));
        Assert.Equal("approval_unavailable", error.Code);
        Assert.DoesNotContain("private", error.Message);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RouteApprovalResolver.ResolveAsync(
            student, [], [Requirement()], [candidate], [], [new FailingSource(new OperationCanceledException(cancellation.Token))], cancellation.Token));
    }

    private ConcreteRouteUnit Unit() => new(Guid.NewGuid(), concrete, type, 1, true, true);
    private RouteRequirementUnit Requirement() => new(Guid.NewGuid(), type, 1);
    private ExistingActivityCandidate Candidate(Guid activity) => new(Guid.NewGuid(), student, activity, type,
        DateTimeOffset.UtcNow, true, true, new ActivityApproval(false, "old"));
    private sealed class Source(IReadOnlyList<ActivityResultStatus> states) : ITransactionalActivityApprovalSource
    {
        public IReadOnlyCollection<Guid> Requested { get; private set; } = [];
        public Task<IReadOnlyList<ActivityResultStatus>> FindAsync(Guid studentId, IReadOnlyCollection<Guid> ids, CancellationToken token)
        { Requested = ids.ToArray(); return Task.FromResult(states); }
    }
    private sealed class FailingSource(Exception error) : ITransactionalActivityApprovalSource
    {
        public Task<IReadOnlyList<ActivityResultStatus>> FindAsync(Guid studentId, IReadOnlyCollection<Guid> ids, CancellationToken token) => throw error;
    }
}
