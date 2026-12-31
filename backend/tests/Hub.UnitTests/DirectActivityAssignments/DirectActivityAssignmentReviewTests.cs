using Hub.Business.DirectActivityAssignments;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectActivityAssignmentReviewTests
{
    [Fact]
    public async Task ReviewIsTransientAndOmitsUnauthorizedBusinessData()
    {
        var actor=Guid.NewGuid(); var student=Guid.NewGuid(); var denied=Guid.NewGuid(); var a=DirectTestData.Activity();
        var state=DirectTestData.State(false) with {StudentId=student};
        var service=new DirectActivityAssignmentReviewService(new Catalog([a]),new Reader(state,denied),new());
        var result=await service.ReviewAsync(actor,new([student,denied],[a.Detail.Id]),default);
        Assert.Equal("without_route",Assert.Single(result.Businesses[0].Activities).Relation);
        Assert.NotNull(result.Businesses[0].ReviewVersion);
        Assert.False(result.Businesses[1].Eligible); Assert.Null(result.Businesses[1].DisplayName);
        Assert.Null(result.Businesses[1].ReviewVersion); Assert.Empty(result.Businesses[1].Activities);
    }

    [Fact]
    public void VersionBindsActorBusinessSelectionOrderAndRelevantState()
    {
        var actor=Guid.NewGuid(); var state=DirectTestData.State(); var a=DirectTestData.Activity(); var b=DirectTestData.Activity();
        string Version(Guid who, DirectAssignmentState s, params DirectCatalogActivity[] items) =>
            DirectActivityAssignmentReviewService.Version(who,s,items,new DirectActivityAssignmentPlanner().Plan(s,items));
        var first=Version(actor,state,a,b);
        Assert.Equal(first,Version(actor,state,a,b));
        Assert.NotEqual(first,Version(Guid.NewGuid(),state,a,b));
        Assert.NotEqual(first,Version(actor,state,b,a));
        Assert.NotEqual(first,Version(actor,state with {Exclusions=new HashSet<Guid>{a.Detail.Id}},a,b));
        Assert.NotEqual(first,Version(actor,state with {CurrentRoute=null},a,b));
        Assert.NotEqual(first,Version(actor,state,a with {CatalogVersion="changed"},b));
    }

    [Fact]
    public async Task GroupRejectsCatalogChangeDuringReadInsteadOfMixingBases()
    {
        var a=DirectTestData.Activity(); var student=Guid.NewGuid(); var catalog=new Catalog([a]){Changes=true};
        var service=new DirectActivityAssignmentReviewService(catalog,new Reader(DirectTestData.State() with {StudentId=student},Guid.NewGuid()),new());
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>service.ReviewAsync(Guid.NewGuid(),new([student],[a.Detail.Id]),default));
        Assert.Equal("catalog_changed",error.Code);
    }

    [Fact]
    public async Task ProvenLocalDataFailureBecomesAnOmissionAndDoesNotStopOtherReviews()
    {
        var a=DirectTestData.Activity();var student=Guid.NewGuid();var missing=Guid.NewGuid();
        var service=new DirectActivityAssignmentReviewService(new Catalog([a]),new LocalFailureReader(student,missing),new());
        var view=await service.ReviewAsync(Guid.NewGuid(),new([missing,student],[a.Detail.Id]),default);
        Assert.Equal("business_source_unavailable",view.Businesses[0].Code);Assert.Null(view.Businesses[0].ReviewVersion);
        Assert.Null(view.Businesses[0].DisplayName);Assert.True(view.Businesses[1].Eligible);
    }
    private sealed class LocalFailureReader(Guid student,Guid missing):IDirectActivityAssignmentStateReader
    {
        public Task<DirectStateRead> ReadAsync(Guid actorId,Guid studentId,CancellationToken token)
        {if(studentId==missing)throw new DirectAssignmentException("business_source_unavailable");
            return Task.FromResult(new DirectStateRead(null,DirectTestData.State(false) with {StudentId=student}));}
    }

    private sealed class Reader(DirectAssignmentState state,Guid denied):IDirectActivityAssignmentStateReader
    {
        public Task<DirectStateRead> ReadAsync(Guid actorId,Guid studentId,CancellationToken token)=>Task.FromResult(studentId==denied
            ?new DirectStateRead("permission_denied",null,"No debe filtrarse") : new(null,state,"Sintético"));
    }
    private sealed class Catalog(IReadOnlyList<DirectCatalogActivity> values):IDirectActivityAssignmentCatalog
    {
        public bool Changes {get;init;}
        private int reads;
        public Task<DirectCatalogSnapshot> ReadAsync(CancellationToken token)=>Task.FromResult(new DirectCatalogSnapshot(
            ++reads>1&&Changes ? values.Select(x=>x with {CatalogVersion="changed"}).ToArray():values,"revision"));
        public Task<DirectCatalogPage> FindPageAsync(string? search,int page,string? expectedCatalogRevision,CancellationToken token)=>throw new NotSupportedException();
    }
}
