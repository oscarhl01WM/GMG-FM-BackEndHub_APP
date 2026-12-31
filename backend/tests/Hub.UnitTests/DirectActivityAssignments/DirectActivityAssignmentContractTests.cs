using Hub.Business.DirectActivityAssignments;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentContractTests
{
    [Fact]
    public void RequiresNonemptyDistinctIdentitiesWithoutReordering()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        DirectAssignmentInput.RequireIds([second, first]);
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireIds([]));
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireIds([first, first]));
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireIds([Guid.Empty]));
        var input = new DirectSingleConfirmationInput([new(second, "v2"), new(first, "v1")], "review");
        DirectAssignmentInput.RequireConfirmation(input);
        Assert.Equal(new[] { second, first }, input.Activities.Select(x => x.ActivityId));
    }

    [Fact]
    public void ValidatesAllBatchPreconditionsBeforeProcessing()
    {
        var activity = new DirectActivitySelection(Guid.NewGuid(), "v1");
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireConfirmation(new([activity], "")));
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireConfirmation(new([new(activity.ActivityId, "")], "r")));
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireBatch(new([activity], [new(Guid.NewGuid(), "")])));
        var id = Guid.NewGuid();
        Assert.Throws<DirectAssignmentException>(() => DirectAssignmentInput.RequireBatch(new([activity], [new(id,"r"),new(id,"r")])));
    }

    [Fact]
    public void UncertainCommitOverridesFailureOrigin()
    {
        var error = new DirectAssignmentException("assignment_failed", DirectFailureScope.Business, true);
        Assert.Equal("outcome_unknown", error.Code);
        Assert.Equal("unknown", error.Outcome);
        Assert.True(error.StopsBatch);
        Assert.False(new DirectAssignmentException("assignment_failed", DirectFailureScope.Business).StopsBatch);
        Assert.True(new DirectAssignmentException("source_unavailable", DirectFailureScope.Shared).StopsBatch);
    }

    [Fact]
    public void ClientCannotSupplyLinksOrAnActorAsAuthority()
    {
        var json="{\"activityIds\":[],\"actorId\":\"intruso\",\"links\":[]}";
        Assert.Throws<System.Text.Json.JsonException>(()=>System.Text.Json.JsonSerializer.Deserialize<DirectSingleReviewInput>(json,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
    }
}
