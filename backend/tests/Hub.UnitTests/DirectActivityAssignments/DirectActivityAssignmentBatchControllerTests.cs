using System.Security.Claims;
using Hub.Api.Controllers;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;
namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentBatchControllerTests
{
    [Fact]
    public async Task CandidateIdsUseFilteredSourceWithoutCreatingSelection()
    {
        var source=new Source();var controller=Controller(new Writer(),source);
        var result=Assert.IsType<OkObjectResult>(await controller.CandidateIds("Ana","Especialidad","Coordinación",default));
        Assert.Equal(source.Ids,Assert.IsType<DirectCandidateIdsView>(result.Value).StudentIds);
        Assert.Equal(new RouteSelectionFilter("Ana","Especialidad","Coordinación"),source.Filter);
    }
    [Fact]
    public async Task KnownSharedFailureReturnsCurrentMixedSummary()
    {
        var controller=Controller(new Writer{Code="source_unavailable"},new Source());
        var result=Assert.IsType<OkObjectResult>(await controller.ConfirmBatch(Input(),default));
        var summary=Assert.IsType<DirectBatchConfirmationResult>(result.Value);
        Assert.True(summary.Stopped);Assert.Equal(2,summary.Items.Count);Assert.Equal("source_unavailable",summary.StopCode);
    }
    [Fact]
    public async Task UnknownSecondCommitDoesNotDenyPriorCommits()
    {
        var controller=Controller(new Writer{Code="outcome_unknown"},new Source());
        var result=Assert.IsType<ObjectResult>(await controller.ConfirmBatch(Input(),default));
        Assert.Equal(503,result.StatusCode);Assert.Equal("unknown",Assert.IsType<DirectAssignmentError>(result.Value).Outcome);
    }
    private static DirectBatchConfirmationInput Input()=>new([new(Guid.NewGuid(),"v")],Enumerable.Range(0,3).Select(_=>new DirectBusinessConfirmationInput(Guid.NewGuid(),"r")).ToArray());
    private static DirectActivityAssignmentsController Controller(Writer writer,Source source)
    {
        var service=new DirectActivityAssignmentService(writer);
        return new(null!,null!,service,source,new(service)){ControllerContext=new(){HttpContext=new DefaultHttpContext{User=new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier,Guid.NewGuid().ToString()),new Claim("sid",Guid.NewGuid().ToString())],"test"))}}};
    }
    private sealed class Source:IRouteSelectionSource
    {
        public Guid[] Ids{get;}=[Guid.NewGuid(),Guid.NewGuid()]; public RouteSelectionFilter? Filter{get;private set;}
        public Task<IReadOnlyList<Guid>> FindAllFilteredAsync(Guid actorId,RouteSelectionFilter filter,CancellationToken token){Filter=filter;return Task.FromResult<IReadOnlyList<Guid>>(Ids);}
        public Task<IReadOnlyList<Guid>> FindEligibleAsync(Guid actorId,IReadOnlyCollection<Guid> ids,CancellationToken token)=>throw new NotSupportedException();
    }
    private sealed class Writer:IDirectActivityAssignmentWriter
    {
        public string Code{get;init;}="source_unavailable";private int count;
        public Task<DirectConfirmationResult> ConfirmAsync(Guid actorId,Guid studentId,DirectSingleConfirmationInput input,CancellationToken token)
        {if(++count==2)throw new DirectAssignmentException(Code,DirectFailureScope.Shared,Code=="outcome_unknown",true);
            return Task.FromResult(new DirectConfirmationResult(studentId,"applied",null,"Asignado",[]));}
    }
}
