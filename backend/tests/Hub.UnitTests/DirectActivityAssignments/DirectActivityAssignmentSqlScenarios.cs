using System.Data.Common;
using System.Text.Json;
using Hub.Api.Observability;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Students;
using Hub.Repositories.Activities;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Coverages;
using Hub.Repositories.DirectActivityAssignments;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed partial class DirectActivityAssignmentWriterTests
{
    [DirectSqlFact]
    public async Task R04S03_ManualOccupationInvalidatesReviewAndExclusionIsPreserved()
    {
        var fixture=await SeedAsync(true);var before=await ReviewAsync(fixture);var root=before.Businesses[0].CurrentRoute!;
        Guid assignmentId;
        await using(var manual=Database())
        {
            var detail=await new ActivityCatalogRepository(manual,new SystemClock()).FindAsync(fixture.Activities[0],default);
            var writer=new ManualRouteLinkRepository(manual,new SystemClock(),new TransactionalSecurityEventWriter(manual),new ActivityCatalogRepository(manual,new SystemClock()),new());
            var auth=new SqlRouteAssignmentMutationAuthorizer(manual,BusinessAuth(manual),new TransactionalSecurityEventWriter(manual),new SystemClock());
            var context=new AssignmentBusinessContext(fixture.Student,fixture.State,null,"synthetic");
            var result=await auth.ExecuteAsync(fixture.Actor,context,async token=>{
                await writer.StageAsync(new(fixture.Actor,root.RouteAssignmentId,before.Businesses[0].Activities[0].Unit!.UnitId,
                    root.Version,null,detail!.Id,detail.Version),fixture.Student,token);return true;
            },default);
            Assert.True(result.Decision.Allowed);
            assignmentId=await manual.ActivityAssignments.Where(x=>x.StudentId==fixture.Student&&x.ActivityId==fixture.Activities[0]).Select(x=>x.Id).SingleAsync();
        }
        await using(var stale=Database())Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(stale,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(before),default))).Code);
        var linked=await ReviewAsync(fixture);
        await using(var unlink=Database())
        {
            var repository=new ManualRouteLinkRepository(unlink,new SystemClock(),new TransactionalSecurityEventWriter(unlink),new ActivityCatalogRepository(unlink,new SystemClock()),new());
            var authorizer=new SqlRouteAssignmentMutationAuthorizer(unlink,BusinessAuth(unlink),new TransactionalSecurityEventWriter(unlink),new SystemClock());
            await authorizer.ExecuteAsync(fixture.Actor,new(fixture.Student,fixture.State,null,"synthetic"),async token=>{
                await repository.StageAsync(new(fixture.Actor,root.RouteAssignmentId,linked.Businesses[0].Activities[0].Unit!.UnitId,
                    linked.Businesses[0].CurrentRoute!.Version,null),fixture.Student,token);return true;
            },default);
        }
        var after=await ReviewAsync(fixture);Assert.Equal("extra",after.Businesses[0].Activities[0].Relation);
        Assert.Equal(assignmentId,after.Businesses[0].Activities[0].AssignmentId);
        await using var db=Database();await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(after),default);
        Assert.True(await db.RouteActivityExclusions.AnyAsync(x=>x.RouteAssignmentId==root.RouteAssignmentId&&x.ActivityId==fixture.Activities[0]));
        Assert.False(await db.RouteUnitLinks.AnyAsync(x=>x.ActivityAssignmentId==assignmentId));
    }

    [DirectSqlFact]
    public async Task R04S04S09_RetirementKeepsResultsAndNewReviewCreatesNewIdentity()
    {
        var fixture=await SeedAsync();var before=await ReviewAsync(fixture);DirectConfirmationResult saved;
        await using(var first=Database())saved=await Writer(first,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(before),default);
        var old=saved.Activities[0].AssignmentId;
        await using(var result=Database())
        {
            result.ActivityResults.Add(new(){Id=Guid.NewGuid(),AssignmentId=old,Version=Guid.NewGuid(),Values="{\"criterionValue\":true,\"modules\":[],\"fields\":[]}",CriterionState="passed",IsComplete=true});
            await result.SaveChangesAsync();
        }
        await using(var retire=Database())
        {
            var executor=new SqlActivityRetirementExecutor(retire,BusinessAuth(retire),new TransactionalSecurityEventWriter(retire),new SystemClock());
            Assert.Equal("retired",(await executor.ExecuteAsync(new(fixture.Actor,old,Guid.NewGuid().ToString("N"),"Retiro sintético"),
                new(fixture.Student,fixture.State,null,"synthetic"),default)).Code);
        }
        var fresh=await ReviewAsync(fixture);await using var db=Database();
        var second=await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(fresh),default);
        var current=second.Activities[0].AssignmentId;Assert.NotEqual(old,current);
        Assert.Equal(1,(await db.ActivityAssignments.SingleAsync(x=>x.Id==old)).Status);
        Assert.True(await db.ActivityResults.AnyAsync(x=>x.AssignmentId==old));Assert.False(await db.ActivityResults.AnyAsync(x=>x.AssignmentId==current));
        var view=await new SqlStudentActivityAssignmentsQuery(db,[new Source(fixture)],BusinessAuth(db),new TransactionalSecurityEventWriter(db),new SystemClock()).FindAsync(fixture.Actor,fixture.Student,default);
        Assert.Contains(view.Assignments!,x=>x.AssignmentId==old&&!x.IsActive&&x.Relation is null);
        Assert.Contains(view.Assignments!,x=>x.AssignmentId==current&&x.IsActive&&x.Relation=="without_route");
    }

    [DirectSqlFact]
    public async Task R04S07_GroupRollbackContinuesOnlyForProvenIsolatedFailure()
    {
        foreach(var shared in new[]{false,true})
        {
            var fixtures=await GroupAsync();var input=await GroupInputAsync(fixtures);
            var port=new GroupSqlWriter(fixtures,shared?"source_unavailable":"assignment_failed");
            var result=await new DirectActivityAssignmentBatchService(new(port)).ConfirmAsync(fixtures[0].Actor,input,default);
            Assert.Equal(shared,result.Stopped);Assert.Equal(shared?2:3,port.Calls);
            await using var db=Database();
            Assert.Equal(2,await db.ActivityAssignments.CountAsync(x=>x.StudentId==fixtures[0].Student));
            Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixtures[1].Student));
            Assert.Equal(shared?0:2,await db.ActivityAssignments.CountAsync(x=>x.StudentId==fixtures[2].Student));
        }
    }

    [DirectSqlFact]
    public async Task R04S07_CatalogChangeAfterFirstCommitStopsRemainingBusinesses()
    {
        var fixtures=await GroupAsync();var input=await GroupInputAsync(fixtures);var port=new GroupSqlWriter(fixtures,null,true);
        var result=await new DirectActivityAssignmentBatchService(new(port)).ConfirmAsync(fixtures[0].Actor,input,default);
        Assert.True(result.Stopped);Assert.Equal("activity_hidden",result.StopCode);Assert.Equal(2,port.Calls);
        await using var db=Database();Assert.Equal(2,await db.ActivityAssignments.CountAsync(x=>x.StudentId==fixtures[0].Student));
        Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixtures[1].Student||x.StudentId==fixtures[2].Student));
    }

    [DirectSqlFact]
    public async Task R04S07_VerifiedLocalMissingDataContinuesButUnprovedIsolationStops()
    {
        foreach(var isolated in new[]{true,false})
        {
            var fixtures=await GroupAsync();var input=await GroupInputAsync(fixtures);
            fixtures[1]=fixtures[1] with {State=BusinessLifecycleState.Unknown,IsolatedStateFailure=isolated};
            var port=new GroupSqlWriter(fixtures);var result=await new DirectActivityAssignmentBatchService(new(port)).ConfirmAsync(fixtures[0].Actor,input,default);
            Assert.Equal(!isolated,result.Stopped);Assert.Equal(isolated?3:2,port.Calls);
            Assert.Equal(isolated?"business_source_unavailable":"source_unavailable",result.Items[1].Code);
            Assert.Equal("skipped",result.Items[1].Status);
            await using var db=Database();Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixtures[1].Student));
        }
    }

    [DirectSqlFact]
    public async Task R04S08_OldPreconditionDoesNotReplayButNewReviewPreservesActiveAssignments()
    {
        var fixture=await SeedAsync();var input=Input(await ReviewAsync(fixture));
        await using(var first=Database())await Writer(first,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
        await using(var stale=Database())Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(stale,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default))).Code);
        var fresh=Input(await ReviewAsync(fixture));await using var next=Database();
        Assert.Equal("already_assigned",(await Writer(next,fixture).ConfirmAsync(fixture.Actor,fixture.Student,fresh,default)).Status);
        Assert.Equal(2,await next.SecurityEvents.CountAsync(x=>x.ActorAccountId==fixture.Actor&&x.Action==SecurityEventAction.ActivityAssignmentCreated));
    }

    [DirectSqlFact]
    public async Task R04S10_NewRouteAssignedThroughRut03InvalidatesNoRouteReview()
    {
        var fixture=await SeedAsync();var before=await ReviewAsync(fixture);var route=Guid.NewGuid();var version=Guid.NewGuid();var now=DateTimeOffset.UtcNow;
        await using(var seed=Database())
        {
            var type=await seed.CatalogActivities.Where(x=>x.Id==fixture.Activities[0]).Select(x=>x.TypeId).SingleAsync();
            seed.Routes.Add(new(route,fixture.Actor,now));seed.RouteVersions.Add(new(version,route,1,"Ruta nueva",true,null,fixture.Actor,now));
            seed.RouteVersionRequirements.Add(new(Guid.NewGuid(),version,type,1));await seed.SaveChangesAsync();
        }
        await using(var assign=Database())
        {
            var current=await assign.RouteVersions.AsNoTracking().SingleAsync(x=>x.Id==version);
            var repository=new RouteAssignmentRepository(assign,new SqlRouteVersionLock(assign));
            var auth=new SqlRouteAssignmentMutationAuthorizer(assign,BusinessAuth(assign),new TransactionalSecurityEventWriter(assign),new SystemClock());
            await auth.ExecuteAsync(fixture.Actor,new(fixture.Student,fixture.State,null,"synthetic"),async token=>{
                await repository.StageAsync(new(new(Guid.NewGuid(),fixture.Student,version,fixture.Actor,now),Convert.ToBase64String(current.Version),null,[],[],[],new Dictionary<Guid,string>()),token);return true;
            },default);
        }
        await using var db=Database();Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(before),default))).Code);
        Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
        Assert.Single(await db.RouteAssignments.Where(x=>x.StudentId==fixture.Student).ToArrayAsync());
    }

    [DirectSqlFact]
    public async Task R04S11_ResultChangesDoNotInvalidateReviewOrContributeAnExtraToProgress()
    {
        var fixture=await SeedAsync(true);var first=await ReviewAsync(fixture);DirectConfirmationResult saved;
        await using(var create=Database())saved=await Writer(create,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(first),default);
        var current=await ReviewAsync(fixture);var linked=saved.Activities[0].AssignmentId;var extraId=Guid.NewGuid();
        await using(var seed=Database())
        {
            var type=await seed.CatalogActivities.Where(x=>x.Id==fixture.Activities[0]).Select(x=>x.TypeId).SingleAsync();
            seed.CatalogActivities.Add(new(extraId,type,extraId.ToString("N"),"Extra sintética",true,"[]","[{\"kind\":\"attendance\"}]",fixture.Actor,DateTimeOffset.UtcNow));
            seed.ActivityResults.Add(new(){Id=Guid.NewGuid(),AssignmentId=linked,Version=Guid.NewGuid(),Values="{\"criterionValue\":true,\"modules\":[],\"fields\":[]}",CriterionState="passed",IsComplete=true});
            await seed.SaveChangesAsync();
        }
        await using(var same=Database())Assert.Equal("already_assigned",(await Writer(same,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(current),default)).Status);
        var extraFixture=fixture with {Activities=[extraId]};var extraReview=await ReviewAsync(extraFixture);Assert.Equal("extra",Assert.Single(extraReview.Businesses[0].Activities).Relation);
        Guid assignment;
        await using(var create=Database())assignment=Assert.Single((await Writer(create,extraFixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(extraReview),default)).Activities).AssignmentId;
        await using(var seed=Database())
        {
            seed.ActivityResults.Add(new(){Id=Guid.NewGuid(),AssignmentId=assignment,Version=Guid.NewGuid(),Values="{\"criterionValue\":true,\"modules\":[],\"fields\":[]}",CriterionState="passed",IsComplete=true});await seed.SaveChangesAsync();
        }
        await using var db=Database();
        var capability=new SqlSyncCapabilityStateReader(db);
        var source=new SqlRouteProgressSource(db,BusinessAuth(db),new SqlActivityResultSessionValidator(db,new ResultSession(fixture.Session),new SystemClock()),capability,new SyncEvidenceReader(db,capability));
        var progress=(await source.ReadAsync(fixture.Actor,[fixture.Student],default))[fixture.Student];
        Assert.Equal(2,progress.RouteProgress.Total);Assert.Equal(1,progress.RouteProgress.Completed);
        Assert.False(await db.RouteUnitLinks.AnyAsync(x=>x.ActivityAssignmentId==assignment));
    }

    [DirectSqlFact]
    public async Task R04S12_CommitUncertaintyIsReportedEvenWhenRowsActuallyCommitted()
    {
        var fixture=await SeedAsync();var input=Input(await ReviewAsync(fixture));
        await using(var uncertain=Database(null,new ThrowAfterCommit()))
        {
            var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(uncertain,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default));
            Assert.Equal("unknown",error.Outcome);Assert.Equal("outcome_unknown",error.Code);
        }
        await using var check=Database();Assert.Equal(2,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Student));
    }

    [DirectSqlFact]
    public async Task R04S10_IdentityChangeDuringContextReadCannotUseOldAuthorization()
    {
        var fixture=await SeedAsync();var input=Input(await ReviewAsync(fixture));await using var db=Database();
        var states=new DirectActivityAssignmentStateReader(db,[new IdentityChangingSource(fixture)],Authorizer(db,fixture));
        var writer=new DirectActivityAssignmentWriter(db,states,new(db),Authorizer(db,fixture),new(),new(),new TransactionalSecurityEventWriter(db),new SystemClock());
        Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>writer.ConfirmAsync(fixture.Actor,fixture.Student,input,default))).Code);
        Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
    }

    [DirectSqlFact]
    public async Task R04S12_ExistingUniqueAndBelongingConstraintsRejectInvalidRows()
    {
        var fixture=await SeedAsync(true);var input=Input(await ReviewAsync(fixture));
        await using(var create=Database())await Writer(create,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
        ActivityAssignmentRow original;
        await using(var read=Database())original=await read.ActivityAssignments.AsNoTracking().FirstAsync(x=>x.StudentId==fixture.Student);
        ActivityAssignmentRow Clone(Guid student)=>new(){Id=Guid.NewGuid(),StudentId=student,ActivityId=original.ActivityId,TypeId=original.TypeId,
            AssignedByUserId=fixture.Actor,AssignedAtUtc=DateTimeOffset.UtcNow,CriterionSnapshot=original.CriterionSnapshot,TemplateSnapshot=original.TemplateSnapshot};
        await using(var duplicate=Database())
        {
            duplicate.ActivityAssignments.Add(Clone(fixture.Student));
            var error=await Assert.ThrowsAsync<DbUpdateException>(()=>duplicate.SaveChangesAsync());
            Assert.Contains(((Microsoft.Data.SqlClient.SqlException)error.InnerException!).Number,new[]{2601,2627});
        }
        Guid foreignAssignment;Guid historical;Guid version;Guid unit;
        await using(var setup=Database())
        {
            var student=Guid.NewGuid();setup.Students.Add(new(student,$"deal-{student:N}",$"contact-{student:N}"));
            var other=Clone(student);foreignAssignment=other.Id;setup.ActivityAssignments.Add(other);
            var root=await setup.RouteAssignments.AsNoTracking().SingleAsync(x=>x.StudentId==fixture.Student);
            historical=Guid.NewGuid();version=root.RouteVersionId;
            setup.RouteAssignments.Add(new(){Id=historical,StudentId=fixture.Student,RouteVersionId=version,Status=1,CreatedByUserId=fixture.Actor,CreatedAtUtc=DateTimeOffset.UtcNow});
            unit=await setup.RouteVersionRequirements.Where(x=>x.RouteVersionId==version).Select(x=>x.Id).SingleAsync();await setup.SaveChangesAsync();
        }
        await using(var invalid=Database())
        {
            invalid.RouteUnitLinks.Add(new(){Id=Guid.NewGuid(),StudentId=fixture.Student,RouteAssignmentId=historical,RouteVersionId=version,
                ActivityAssignmentId=foreignAssignment,ActivityId=original.ActivityId,TypeId=original.TypeId,RequirementUnitId=unit});
            var error=await Assert.ThrowsAsync<DbUpdateException>(()=>invalid.SaveChangesAsync());
            Assert.Equal(547,((Microsoft.Data.SqlClient.SqlException)error.InnerException!).Number);
        }
        await using var check=Database();Assert.Equal(2,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Student&&x.Status==0));
    }

    [DirectSqlFact]
    public async Task MeasuresFiftySyntheticBusinessesWithoutDefiningAProductLimit()
    {
        var fixtures=await GroupAsync(50);var watch=System.Diagnostics.Stopwatch.StartNew();var memory=GC.GetTotalMemory(false);DirectReviewView review;
        await using(var db=Database())review=await new DirectActivityAssignmentReviewService(new DirectActivityAssignmentCatalogQuery(db),
            new DirectActivityAssignmentStateReader(db,[new GroupSource(fixtures)],Authorizer(db,fixtures[0])),new())
            .ReviewAsync(fixtures[0].Actor,new(fixtures.Select(x=>x.Student).ToArray(),fixtures[0].Activities),default);
        var input=new DirectBatchConfirmationInput(review.Activities.Select(x=>new DirectActivitySelection(x.ActivityId,x.CatalogVersion)).ToArray(),
            review.Businesses.Select(x=>new DirectBusinessConfirmationInput(x.StudentId,x.ReviewVersion!)).ToArray());
        var result=await new DirectActivityAssignmentBatchService(new(new GroupSqlWriter(fixtures))).ConfirmAsync(fixtures[0].Actor,input,default);
        Assert.Equal(50,result.Items.Count);Assert.All(result.Items,x=>Assert.Equal("applied",x.Status));
        output.WriteLine($"Capacidad sintética RUT-04: negocios=50; actividades=2; ms={watch.ElapsedMilliseconds}; memoria_delta_bytes={GC.GetTotalMemory(false)-memory}");
    }

    private static BusinessAuthorizationService BusinessAuth(HubDbContext db)=>new(new UserAccountRepository(db),new CoverageAuthorizationReader(db),new NoopSink(),new SystemClock());
    private static async Task<Fixture[]> GroupAsync(int count=3)
    {
        var first=await SeedAsync();var result=new List<Fixture>{first};await using var db=Database();
        for(var i=1;i<count;i++){var student=Guid.NewGuid();db.Students.Add(new StudentRecord(student,$"deal-{student:N}",$"contact-{student:N}"));result.Add(first with {Student=student});}
        await db.SaveChangesAsync();return result.ToArray();
    }
    private static async Task<DirectBatchConfirmationInput> GroupInputAsync(Fixture[] fixtures)
    {
        var views=new List<DirectReviewView>();foreach(var f in fixtures)views.Add(await ReviewAsync(f));
        return new(views[0].Activities.Select(x=>new DirectActivitySelection(x.ActivityId,x.CatalogVersion)).ToArray(),
            fixtures.Select((f,i)=>new DirectBusinessConfirmationInput(f.Student,views[i].Businesses[0].ReviewVersion!)).ToArray());
    }
    private sealed class GroupSqlWriter(Fixture[] fixtures,string? failCode=null,bool hideAfterFirst=false):IDirectActivityAssignmentWriter
    {
        public int Calls{get;private set;}
        public async Task<DirectConfirmationResult> ConfirmAsync(Guid actorId,Guid studentId,DirectSingleConfirmationInput input,CancellationToken token)
        {
            var index=++Calls;await using var db=Database(index==2&&failCode is not null?new KnownFailureAfterSave(failCode):null);
            var result=await Writer(db,fixtures.Single(f=>f.Student==studentId)).ConfirmAsync(actorId,studentId,input,token);
            if(index==1&&hideAfterFirst){await using var edit=Database();(await edit.CatalogActivities.SingleAsync(x=>x.Id==fixtures[0].Activities[0]))
                .ApplySource("Oculta sintética",false,actorId,DateTimeOffset.UtcNow);await edit.SaveChangesAsync(token);}
            return result;
        }
    }
    private sealed class KnownFailureAfterSave(string code):SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e,int result,CancellationToken token=default)=>
            throw new DirectAssignmentException(code,code=="assignment_failed"?DirectFailureScope.Business:DirectFailureScope.Shared,false,true);
    }
    private sealed class IdentityChangingSource(Fixture fixture):IAssignmentBusinessContextSource
    {
        public async Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId,Guid studentId,CancellationToken token)
        {
            await using var db=Database();(await db.Students.SingleAsync(x=>x.Id==fixture.Student,token)).ChangeContact("contacto-sintético-nuevo");
            await db.SaveChangesAsync(token);return new(studentId,fixture.State,null,"synthetic");
        }
    }
    private sealed class GroupSource(Fixture[] fixtures):IAssignmentBusinessContextSource
    {
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId,Guid studentId,CancellationToken token)=>
            Task.FromResult<AssignmentBusinessContext?>(fixtures.Any(f=>f.Student==studentId)?new(studentId,BusinessLifecycleState.Active,null,"synthetic"):null);
    }
    private sealed class ThrowAfterCommit:DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(DbTransaction transaction,TransactionEndEventData e,CancellationToken token=default)=>throw new InvalidOperationException("Respuesta SQL sintética perdida después del commit.");
    }
    private sealed record ResultSession(Guid? SessionId):IResultSessionContext;
}
