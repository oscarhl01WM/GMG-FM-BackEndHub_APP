using Hub.Business.DirectActivityAssignments;
using Xunit;
namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentBatchTests
{
    [Theory]
    [InlineData("permission_denied",false,"skipped")]
    [InlineData("business_source_unavailable",false,"skipped")]
    [InlineData("assignment_failed",true,"failed")]
    public async Task ProvenBusinessFailuresAllowFollowingBusiness(string code,bool started,string status)
    {
        var writer=new Writer(2,new(code,DirectFailureScope.Business,false,started));
        var result=await Service(writer).ConfirmAsync(Guid.NewGuid(),Input(),default);
        Assert.False(result.Stopped);Assert.Equal(3,writer.Calls);Assert.Equal(status,result.Items[1].Status);
        Assert.Equal("applied",result.Items[2].Status);
    }
    [Theory]
    [InlineData("catalog_changed",DirectFailureScope.Catalog)]
    [InlineData("source_unavailable",DirectFailureScope.Shared)]
    [InlineData("session_invalid",DirectFailureScope.Session)]
    public async Task SharedFailureStopsEvenAfterConfirmedRollback(string code,DirectFailureScope scope)
    {
        var writer=new Writer(2,new(code,scope,false,true));
        var result=await Service(writer).ConfirmAsync(Guid.NewGuid(),Input(),default);
        Assert.True(result.Stopped);Assert.Equal(code,result.StopCode);Assert.Equal(2,writer.Calls);
        Assert.Equal(2,result.Items.Count);Assert.Equal("applied",result.Items[0].Status);
        Assert.Equal("failed",result.Items[1].Status);
    }
    [Fact]
    public async Task UnknownCommitDoesNotBecomeFailedOrGloballyNotApplied()
    {
        var writer=new Writer(2,new("source_unavailable",DirectFailureScope.Shared,true,true));
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Service(writer).ConfirmAsync(Guid.NewGuid(),Input(),default));
        Assert.Equal("unknown",error.Outcome);Assert.Equal("outcome_unknown",error.Code);Assert.Equal(2,writer.Calls);
    }
    [Fact]
    public async Task SharedFailureBeforeAnyWorkHasNoCommit()
    {
        var writer=new Writer(1,new("source_unavailable",DirectFailureScope.Shared));
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Service(writer).ConfirmAsync(Guid.NewGuid(),Input(),default));
        Assert.Equal("not_applied",error.Outcome);Assert.Equal(1,writer.Calls);
    }
    [Fact]
    public async Task EntireInputIsValidatedBeforeFirstBusiness()
    {
        var writer=new Writer(100,new("assignment_failed"));var input=Input();
        await Assert.ThrowsAsync<DirectAssignmentException>(()=>Service(writer).ConfirmAsync(Guid.NewGuid(),input with {
            Businesses=[input.Businesses[0],input.Businesses[1] with {ExpectedReviewVersion=""}]},default));
        Assert.Equal(0,writer.Calls);
    }
    [Fact]
    public async Task CancellationStopsWithoutRetrying()
    {
        using var cts=new CancellationTokenSource();cts.Cancel();var writer=new Writer(100,new("assignment_failed"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Service(writer).ConfirmAsync(Guid.NewGuid(),Input(),cts.Token));
        Assert.Equal(0,writer.Calls);
    }
    private static DirectActivityAssignmentBatchService Service(Writer writer)=>new(new DirectActivityAssignmentService(writer));
    private static DirectBatchConfirmationInput Input()=>new([new(Guid.NewGuid(),"v")],Enumerable.Range(0,3).Select(_=>new DirectBusinessConfirmationInput(Guid.NewGuid(),"r")).ToArray());
    private sealed class Writer(int failureAt,DirectAssignmentException error):IDirectActivityAssignmentWriter
    {
        public int Calls{get;private set;}
        public Task<DirectConfirmationResult> ConfirmAsync(Guid actorId,Guid studentId,DirectSingleConfirmationInput input,CancellationToken token)
        {
            if(++Calls==failureAt)throw error;
            return Task.FromResult(new DirectConfirmationResult(studentId,"applied",null,"Asignado",[]));
        }
    }
}
