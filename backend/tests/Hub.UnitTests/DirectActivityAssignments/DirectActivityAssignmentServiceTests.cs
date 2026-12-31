using Hub.Business.DirectActivityAssignments;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentServiceTests
{
    [Fact]
    public async Task InvalidInputNeverInvokesWriter()
    {
        var writer=new Writer(); var service=new DirectActivityAssignmentService(writer);
        await Assert.ThrowsAsync<DirectAssignmentException>(()=>service.ConfirmAsync(Guid.NewGuid(),Guid.NewGuid(),new([],"r"),default));
        Assert.Equal(0,writer.Calls);
    }
    [Fact]
    public async Task UnknownOutcomeIsNotRetried()
    {
        var writer=new Writer{Unknown=true}; var service=new DirectActivityAssignmentService(writer);
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>service.ConfirmAsync(Guid.NewGuid(),Guid.NewGuid(),
            new([new(Guid.NewGuid(),"v")],"r"),default));
        Assert.Equal("unknown",error.Outcome); Assert.Equal(1,writer.Calls);
    }
    private sealed class Writer:IDirectActivityAssignmentWriter
    {
        public int Calls {get;private set;} public bool Unknown {get;init;}
        public Task<DirectConfirmationResult> ConfirmAsync(Guid actorId,Guid studentId,DirectSingleConfirmationInput input,CancellationToken token)
        { Calls++; throw new DirectAssignmentException("source_unavailable",DirectFailureScope.Shared,Unknown); }
    }
}
