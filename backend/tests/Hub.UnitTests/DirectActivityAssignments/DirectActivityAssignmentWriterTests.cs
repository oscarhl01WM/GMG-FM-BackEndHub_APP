using Hub.Api.Observability;
using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.Identity;
using Hub.Business.RouteAssignments;
using Hub.Models.Activities;
using Hub.Models.ActivityTypes;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Models.Routes;
using Hub.Models.Students;
using Hub.Repositories.DirectActivityAssignments;
using Hub.Repositories.Coverages;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed class DirectSqlFactAttribute : FactAttribute
{
    public DirectSqlFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HUB_RUT04_TEST_CONNECTION")))
            Skip="Requiere una base SQL sintética exclusiva de RUT-04.";
    }
}

public sealed partial class DirectActivityAssignmentWriterTests
{
    [DirectSqlFact]
    public async Task CreatesWithoutRouteAndPreservesExistingIdentityOnNewReview()
    {
        var fixture=await SeedAsync(); var review=await ReviewAsync(fixture); DirectConfirmationResult result;
        await using(var db=Database()) result=await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(review),default);
        Assert.All(result.Activities,x=>Assert.Equal("without_route",x.Relation));
        await using(var db=Database())
        {
            var rows=await db.ActivityAssignments.Where(x=>x.StudentId==fixture.Student).ToArrayAsync();
            Assert.Equal(2,rows.Length); Assert.All(rows,x=>Assert.Contains("principalSource",x.TemplateSnapshot));
            Assert.False(await db.RouteAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
            Assert.False(await db.ActivityResults.AnyAsync(x=>rows.Select(r=>r.Id).Contains(x.AssignmentId)));
        }
        var next=await ReviewAsync(fixture);
        await using(var db=Database())
        {
            var again=await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(next),default);
            Assert.Equal("already_assigned",again.Status);
            Assert.Equal(result.Activities.Select(x=>x.AssignmentId),again.Activities.Select(x=>x.AssignmentId));
            Assert.Equal(2,await db.SecurityEvents.CountAsync(x=>x.ActorAccountId==fixture.Actor&&x.Action==SecurityEventAction.ActivityAssignmentCreated));
        }
    }

    [DirectSqlFact]
    public async Task TwoConfirmationsCannotCreateTwoActiveAssignments()
    {
        var fixture=await SeedAsync(); var input=Input(await ReviewAsync(fixture));
        async Task<string> Attempt()
        {
            await using var db=Database();
            try{return (await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default)).Status;}
            catch(DirectAssignmentException e){return e.Code;}
        }
        var results=await Task.WhenAll(Attempt(),Attempt()).WaitAsync(TimeSpan.FromSeconds(25));
        Assert.Contains("applied",results); Assert.Contains("business_changed",results);
        await using var check=Database();
        Assert.Equal(2,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Student&&x.Status==0));
    }

    [DirectSqlFact]
    public async Task RevertsAssignmentsLinksAndSuccessAuditWhenSaveFailsAfterSqlWrites()
    {
        var fixture=await SeedAsync(true); var input=Input(await ReviewAsync(fixture));
        await using(var db=Database(new ThrowAfterSave()))
        {
            var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default));
            Assert.Equal("source_unavailable",error.Code); Assert.False(error.OutcomeUnknown);
        }
        await using var check=Database();
        Assert.False(await check.ActivityAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
        Assert.False(await check.RouteUnitLinks.AnyAsync(x=>x.StudentId==fixture.Student));
        Assert.False(await check.SecurityEvents.AnyAsync(x=>x.ActorAccountId==fixture.Actor));
    }

    [DirectSqlFact]
    public async Task UsesInactiveAssignedVersionAndPrioritizesConcreteBeforeReservedSlot()
    {
        var fixture=await SeedAsync(true); var review=await ReviewAsync(fixture);
        Assert.Equal("requirement",review.Businesses[0].Activities[0].Unit!.Kind);
        Assert.Equal("activity",review.Businesses[0].Activities[1].Unit!.Kind);
        await using var db=Database(); var result=await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,Input(review),default);
        Assert.All(result.Activities,x=>Assert.Equal("route",x.Relation));
        Assert.Equal(2,await db.RouteUnitLinks.CountAsync(x=>x.StudentId==fixture.Student));
        Assert.Single(await db.RouteAssignments.Where(x=>x.StudentId==fixture.Student).ToArrayAsync());
    }

    private static HubDbContext Database(ISaveChangesInterceptor? interceptor=null,params IInterceptor[] extras)
    {
        var connection=Environment.GetEnvironmentVariable("HUB_RUT04_TEST_CONNECTION")!;
        var builder=new SqlConnectionStringBuilder(connection);
        Assert.Matches("^HubRut04Test_[A-Za-z0-9]+$",builder.InitialCatalog);
        Assert.StartsWith("127.0.0.1,",builder.DataSource,StringComparison.Ordinal);
        var options=new DbContextOptionsBuilder<HubDbContext>().UseSqlServer(connection);
        if(interceptor is not null)options.AddInterceptors(interceptor);
        if(extras.Length>0)options.AddInterceptors(extras);
        return new(options.Options);
    }
    private static async Task<Fixture> SeedAsync(bool route=false)
    {
        await using var db=Database(); var actor=Guid.NewGuid(); var student=Guid.NewGuid(); var type=Guid.NewGuid();
        var first=Guid.NewGuid(); var second=Guid.NewGuid(); var sid=Guid.NewGuid(); var now=DateTimeOffset.UtcNow;
        db.Accounts.Add(new UserAccount{Id=actor,Email=$"{actor:N}@example.invalid",Role=UserRole.SuperAdmin,
            Status=UserAccountStatus.Active,PasswordHash="synthetic",CreatedAtUtc=now});
        db.Sessions.Add(new UserSession{Id=sid,UserId=actor,CreatedAtUtc=now,ExpiresAtUtc=now.AddHours(1)});
        db.Students.Add(new StudentRecord(student,$"deal-{student:N}",$"contact-{student:N}"));
        db.ActivityTypes.Add(new ActivityType(type,$"Tipo-{type:N}",$"tipo_{type:N}","select"));
        foreach(var id in new[]{first,second})db.CatalogActivities.Add(new CatalogActivity(id,type,id.ToString("N"),"Actividad sintética",true,
            "[]","[{\"kind\":\"attendance\",\"minimum\":null}]",actor,now));
        if(route)
        {
            var routeId=Guid.NewGuid(); var version=Guid.NewGuid();
            db.Routes.Add(new Route(routeId,actor,now)); db.RouteVersions.Add(new RouteVersion(version,routeId,1,"Ruta sintética",false,null,actor,now));
            db.RouteVersionRequirements.Add(new RouteVersionRequirement(Guid.NewGuid(),version,type,1));
            db.RouteVersionActivities.Add(new RouteVersionActivity(Guid.NewGuid(),version,second,2));
            db.RouteAssignments.Add(new RouteAssignmentRow{Id=Guid.NewGuid(),StudentId=student,RouteVersionId=version,CreatedByUserId=actor,CreatedAtUtc=now});
        }
        await db.SaveChangesAsync(); return new(actor,student,sid,[first,second]);
    }
    private static DirectActivityAssignmentMutationAuthorizer Authorizer(HubDbContext db,Fixture fixture)
    {
        var clock=new SystemClock(); var authorization=new BusinessAuthorizationService(new UserAccountRepository(db),new CoverageAuthorizationReader(db),new NoopSink(),clock);
        return new(db,authorization,new TransactionalSecurityEventWriter(db),clock,
            new DirectActivityAssignmentSessionValidator(db,new Session(fixture.Session),clock));
    }
    private static DirectActivityAssignmentStateReader Reader(HubDbContext db,Fixture fixture)=>new(db,[new Source(fixture)],Authorizer(db,fixture));
    private static DirectActivityAssignmentWriter Writer(HubDbContext db,Fixture fixture)=>new(db,Reader(db,fixture),new(db),Authorizer(db,fixture),new(),new(),
        new TransactionalSecurityEventWriter(db),new SystemClock());
    private static async Task<DirectReviewView> ReviewAsync(Fixture fixture)
    {
        await using var db=Database(); return await new DirectActivityAssignmentReviewService(new DirectActivityAssignmentCatalogQuery(db),Reader(db,fixture),new())
            .ReviewAsync(fixture.Actor,new([fixture.Student],fixture.Activities),default);
    }
    private static DirectSingleConfirmationInput Input(DirectReviewView view)=>new(view.Activities.Select(x=>new DirectActivitySelection(x.ActivityId,x.CatalogVersion)).ToArray(),view.Businesses[0].ReviewVersion!);
    private sealed record Fixture(Guid Actor,Guid Student,Guid Session,Guid[] Activities,
        BusinessLifecycleState State=BusinessLifecycleState.Active,Guid? Owner=null,string? OwnerEmail=null,bool IsolatedStateFailure=false);
    private sealed record Session(Guid? SessionId):IDirectActivityAssignmentSessionContext;
    private sealed class Source(Fixture fixture):IAssignmentBusinessContextSource
    {
        public Task<AssignmentBusinessContext?> FindCurrentAsync(Guid actorId,Guid studentId,CancellationToken token)=>
            Task.FromResult<AssignmentBusinessContext?>(studentId==fixture.Student ? new(studentId,fixture.State,fixture.Owner,"synthetic",fixture.OwnerEmail)
                {IsolatedStateDataFailure=fixture.IsolatedStateFailure} : null);
    }
    private sealed class NoopSink:ISecurityEventSink{public Task WriteAsync(SecurityEvent e,CancellationToken t)=>Task.CompletedTask;}
    private sealed class ThrowAfterSave:SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e,int result,CancellationToken token=default)=>throw new InvalidOperationException("Falla sintética después de SQL.");
    }
}
