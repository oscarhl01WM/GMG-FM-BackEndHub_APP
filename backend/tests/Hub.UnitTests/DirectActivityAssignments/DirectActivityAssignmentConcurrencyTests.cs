using System.Data;
using System.Data.Common;
using Hub.Api.ActivityResults;
using Hub.Api.Observability;
using Hub.Business.ActivityResults;
using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Business.RouteAssignments;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Hub.Repositories.ActivityResults;
using Hub.Repositories.Activities;
using Hub.Repositories.DirectActivityAssignments;
using Hub.Repositories.Identity;
using Hub.Repositories.Persistence;
using Hub.Repositories.RouteAssignments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed partial class DirectActivityAssignmentWriterTests
{
    private readonly ITestOutputHelper output;
    public DirectActivityAssignmentWriterTests(ITestOutputHelper output) => this.output=output;
    [DirectSqlFact]
    public async Task R04S02_CatalogEditorAndAssignmentSerializeInBothOrders()
    {
        var fixture=await SeedAsync();var input=Input(await ReviewAsync(fixture));var gate=new HoldAfterSql();
        await using(var writing=Database(gate))
        {
            var writerSid=await SessionIdAsync(writing);var write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await using var editing=Database();var editSid=await SessionIdAsync(editing);
            var activity=await editing.CatalogActivities.SingleAsync(x=>x.Id==fixture.Activities[0]);
            activity.ApplySource("Oculta después de asignar",false,fixture.Actor,DateTimeOffset.UtcNow);
            var edit=editing.SaveChangesAsync();
            try { await AssertWaitingAsync(editSid,edit,"R04-S02 editor");await AssertCatalogReadLocksAsync(writerSid,"R04-S02 asignación"); }
            finally { gate.Release.TrySetResult(); }
            Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);
            await edit.WaitAsync(TimeSpan.FromSeconds(20));
        }
        var reversed=await SeedAsync();var reversedInput=Input(await ReviewAsync(reversed));
        await using(var edit=Database())
        {
            await using var transaction=await edit.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            (await edit.CatalogActivities.SingleAsync(x=>x.Id==reversed.Activities[0])).ApplySource("Oculta antes",false,reversed.Actor,DateTimeOffset.UtcNow);
            await edit.SaveChangesAsync();
            await using var writing=Database();var sid=await SessionIdAsync(writing);
            var write=Writer(writing,reversed).ConfirmAsync(reversed.Actor,reversed.Student,reversedInput,default);
            await AssertWaitingAsync(sid,write,"R04-S02 asignación detrás de editor");
            await transaction.CommitAsync();
            Assert.Equal("activity_hidden",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>write.WaitAsync(TimeSpan.FromSeconds(20)))).Code);
        }
        await using var check=Database();Assert.False(await check.ActivityAssignments.AnyAsync(x=>x.StudentId==reversed.Student));
    }

    [DirectSqlFact]
    public async Task R04S05_SessionRevocationAndAssignmentRespectLockOrderInBothDirections()
    {
        var fixture=await SeedAsync();var input=Input(await ReviewAsync(fixture));var gate=new HoldAfterSql();
        await using(var writing=Database(gate))
        {
            var write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await using var revoking=Database();var sid=await SessionIdAsync(revoking);
            var revoke=revoking.Sessions.Where(x=>x.Id==fixture.Session).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.RevokedAtUtc,DateTimeOffset.UtcNow));
            try { await AssertWaitingAsync(sid,revoke,"R04-S05 revocación detrás de asignación"); }
            finally { gate.Release.TrySetResult(); }
            Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);await revoke.WaitAsync(TimeSpan.FromSeconds(20));
        }
        var reversed=await SeedAsync();var nextInput=Input(await ReviewAsync(reversed));
        await using(var revoke=Database())
        {
            await using var transaction=await revoke.Database.BeginTransactionAsync();
            await revoke.Sessions.Where(x=>x.Id==reversed.Session).ExecuteUpdateAsync(s=>s.SetProperty(x=>x.RevokedAtUtc,DateTimeOffset.UtcNow));
            await using var writing=Database();var sid=await SessionIdAsync(writing);var write=Writer(writing,reversed).ConfirmAsync(reversed.Actor,reversed.Student,nextInput,default);
            await AssertWaitingAsync(sid,write,"R04-S05 asignación detrás de revocación");await transaction.CommitAsync();
            Assert.Equal("session_invalid",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>write.WaitAsync(TimeSpan.FromSeconds(20)))).Code);
        }
        await using var check=Database();Assert.False(await check.ActivityAssignments.AnyAsync(x=>x.StudentId==reversed.Student));
    }

    [DirectSqlFact]
    public async Task R04S04_RetirementAndAdditionalAssignmentSerializeInBothOrders()
    {
        foreach(var retireFirst in new[]{true,false})
        {
            var fixture=await SeedAsync(true);var initial=fixture with {Activities=[fixture.Activities[0]]};Guid old;
            var initialReview=await ReviewAsync(initial);
            await using(var setup=Database())old=(await Writer(setup,initial).ConfirmAsync(fixture.Actor,fixture.Student,Input(initialReview),default)).Activities[0].AssignmentId;
            var input=Input(await ReviewAsync(fixture));var gate=new HoldAfterSql();
            await using var retiring=Database(retireFirst?gate:null);var retireSid=await SessionIdAsync(retiring);
            await using var writing=Database(retireFirst?null:gate);var writeSid=await SessionIdAsync(writing);
            var executor=new SqlActivityRetirementExecutor(retiring,BusinessAuth(retiring),new TransactionalSecurityEventWriter(retiring),new SystemClock());
            Task<ActivityRetirementResult> retirement;Task<DirectConfirmationResult> write;
            if(retireFirst)
            {
                retirement=executor.ExecuteAsync(new(fixture.Actor,old,Guid.NewGuid().ToString("N"),"Retiro sintético concurrente"),new(fixture.Student,fixture.State,null,"synthetic"),default);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
                try {await AssertWaitingAsync(writeSid,write,"R04-S04 adicional detrás de retiro");}
                finally {gate.Release.TrySetResult();}
                Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>write.WaitAsync(TimeSpan.FromSeconds(20)))).Code);
            }
            else
            {
                write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                retirement=executor.ExecuteAsync(new(fixture.Actor,old,Guid.NewGuid().ToString("N"),"Retiro sintético concurrente"),new(fixture.Student,fixture.State,null,"synthetic"),default);
                try {await AssertWaitingAsync(retireSid,retirement,"R04-S04 retiro detrás de adicional");}
                finally {gate.Release.TrySetResult();}
                Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);
            }
            Assert.Equal("retired",(await retirement.WaitAsync(TimeSpan.FromSeconds(20))).Code);
            await using var check=Database();Assert.Equal(1,(await check.ActivityAssignments.SingleAsync(x=>x.Id==old)).Status);
            Assert.Equal(retireFirst?0:1,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Student&&x.Status==0));
            Assert.Single(await check.ActivityAssignments.Where(x=>x.StudentId==fixture.Student&&x.ActivityId==fixture.Activities[0]).ToArrayAsync());
        }
    }

    [DirectSqlFact]
    public async Task R04S03_ManualLinkAndAdditionalAssignmentRespectReviewedOccupancyInBothOrders()
    {
        foreach(var manualFirst in new[]{true,false})
        {
            var fixture=await SeedAsync(true);Guid extra;Guid requirement;Guid rootId;string rootVersion;
            await using(var seed=Database())
            {
                var catalog=await seed.CatalogActivities.SingleAsync(x=>x.Id==fixture.Activities[0]);
                var activity=new Hub.Models.Activities.CatalogActivity(Guid.NewGuid(),catalog.TypeId,"extra-sintética","Extra existente",true,"[]","[{\"kind\":\"attendance\"}]",fixture.Actor,DateTimeOffset.UtcNow);
                seed.CatalogActivities.Add(activity);await seed.SaveChangesAsync();
                var detail=(await new ActivityCatalogRepository(seed,new SystemClock()).FindAsync(activity.Id,default))!;
                var assignment=new ActivityAssignmentSnapshotFactory().Create(Guid.NewGuid(),fixture.Student,fixture.Actor,detail,detail.Version,DateTimeOffset.UtcNow);
                extra=assignment.Id;seed.ActivityAssignments.Add(ActivityAssignmentStaging.ToRow(new(assignment,detail.TypeId)));await seed.SaveChangesAsync();
                var root=await seed.RouteAssignments.AsNoTracking().SingleAsync(x=>x.StudentId==fixture.Student);rootId=root.Id;rootVersion=Convert.ToBase64String(root.Version);
                requirement=await seed.RouteVersionRequirements.Where(x=>x.RouteVersionId==root.RouteVersionId).Select(x=>x.Id).SingleAsync();
            }
            var input=Input(await ReviewAsync(fixture));var gate=new HoldAfterSql();
            await using var manual=Database(manualFirst?gate:null);var manualSid=await SessionIdAsync(manual);
            await using var writing=Database(manualFirst?null:gate);var writeSid=await SessionIdAsync(writing);
            var repository=new ManualRouteLinkRepository(manual,new SystemClock(),new TransactionalSecurityEventWriter(manual),new ActivityCatalogRepository(manual,new SystemClock()),new());
            var auth=new SqlRouteAssignmentMutationAuthorizer(manual,BusinessAuth(manual),new TransactionalSecurityEventWriter(manual),new SystemClock());
            Task<Hub.Business.RouteAssignments.RouteMutationAuthorizationResult<bool>> Link()=>auth.ExecuteAsync(fixture.Actor,new(fixture.Student,fixture.State,null,"synthetic"),async token=>{
                await repository.StageAsync(new(fixture.Actor,rootId,requirement,rootVersion,extra),fixture.Student,token);return true;
            },default);
            Task<Hub.Business.RouteAssignments.RouteMutationAuthorizationResult<bool>> link;Task<DirectConfirmationResult> write;
            if(manualFirst)
            {
                link=Link();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);
                try {await AssertWaitingAsync(writeSid,write,"R04-S03 adicional detrás de vínculo manual");}finally{gate.Release.TrySetResult();}
                Assert.True((await link.WaitAsync(TimeSpan.FromSeconds(20))).Decision.Allowed);
                Assert.Equal("business_changed",(await Assert.ThrowsAsync<DirectAssignmentException>(()=>write.WaitAsync(TimeSpan.FromSeconds(20)))).Code);
            }
            else
            {
                write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));link=Link();
                try {await AssertWaitingAsync(manualSid,link,"R04-S03 vínculo manual detrás de adicional");}finally{gate.Release.TrySetResult();}
                Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);
                Assert.Equal("route_changed",(await Assert.ThrowsAsync<RouteLinkingException>(()=>link.WaitAsync(TimeSpan.FromSeconds(20)))).Code);
            }
            await using var check=Database();
            Assert.Equal(manualFirst,await check.RouteUnitLinks.AnyAsync(x=>x.ActivityAssignmentId==extra));
            Assert.Equal(manualFirst?1:3,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Student&&x.Status==0));
        }
    }

    [DirectSqlFact]
    public async Task R04S10_Rut03WaitsForProtectedAbsenceAndLaterClassifiesDirectActivitiesAsExtras()
    {
        var fixture=await SeedAsync();var now=DateTimeOffset.UtcNow;Guid version=Guid.NewGuid();byte[] revision;
        await using(var seed=Database())
        {
            var route=Guid.NewGuid();var type=await seed.CatalogActivities.Where(x=>x.Id==fixture.Activities[0]).Select(x=>x.TypeId).SingleAsync();
            seed.Routes.Add(new(route,fixture.Actor,now));seed.RouteVersions.Add(new(version,route,1,"Ruta sintética posterior",true,null,fixture.Actor,now));
            seed.RouteVersionRequirements.Add(new(Guid.NewGuid(),version,type,1));await seed.SaveChangesAsync();
            revision=(await seed.RouteVersions.AsNoTracking().SingleAsync(x=>x.Id==version)).Version;
        }
        var input=Input(await ReviewAsync(fixture));var gate=new HoldAfterSql();await using var writing=Database(gate);
        var write=Writer(writing,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default);await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await using var assigning=Database();var sid=await SessionIdAsync(assigning);
        var repository=new RouteAssignmentRepository(assigning,new SqlRouteVersionLock(assigning));
        var authorization=new SqlRouteAssignmentMutationAuthorizer(assigning,BusinessAuth(assigning),new TransactionalSecurityEventWriter(assigning),new SystemClock());
        var assign=authorization.ExecuteAsync(fixture.Actor,new(fixture.Student,fixture.State,null,"synthetic"),async token=>{
            await repository.StageAsync(new(new(Guid.NewGuid(),fixture.Student,version,fixture.Actor,now),Convert.ToBase64String(revision),null,[],[],[],new Dictionary<Guid,string>()),token);return true;
        },default);
        try {await AssertWaitingAsync(sid,assign,"R04-S10 ruta detrás de adicional sin ruta");}finally{gate.Release.TrySetResult();}
        Assert.All((await write.WaitAsync(TimeSpan.FromSeconds(20))).Activities,x=>Assert.Equal("without_route",x.Relation));
        Assert.True((await assign.WaitAsync(TimeSpan.FromSeconds(20))).Decision.Allowed);
        await using var check=Database();var read=await new SqlStudentActivityAssignmentsQuery(check,[new Source(fixture)],BusinessAuth(check),new TransactionalSecurityEventWriter(check),new SystemClock()).FindAsync(fixture.Actor,fixture.Student,default);
        Assert.All(read.Assignments!,x=>Assert.Equal("extra",x.Relation));Assert.Single(read.RouteAssignments!);
    }

    [DirectSqlFact]
    public async Task R04S13_ActualSendRequestAndAdditionalAssignmentUseCompatibleCatalogLocksInBothOrders()
    {
        foreach(var sendFirst in new[]{true,false})
        {
            var f=await SeedSendFixtureAsync();var review=await ReviewAsync(f.Additional);var input=Input(review);
            var approval=new PausingApproval();var gate=new HoldAfterSql();
            await using var sending=Database();var sendingSid=await SessionIdAsync(sending);
            await using var writing=Database(sendFirst?null:gate);var writingSid=await SessionIdAsync(writing);
            var request=SendService(sending,f.Original,approval);
            Task<Hub.Business.RouteAssignments.RouteMutationAuthorizationResult<ActivitySendAccepted>> send;
            Task<DirectConfirmationResult> write;
            if(sendFirst)
            {
                send=request.AcceptAsync(f.Original.Actor,f.Assignment,new(Guid.NewGuid(),"saved",f.ResultVersion.ToString("D"),null,false),default);
                await approval.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                write=Writer(writing,f.Additional).ConfirmAsync(f.Additional.Actor,f.Additional.Student,input,default);
                try {await AssertWaitingAsync(writingSid,write,"R04-S13 adicional detrás de solicitud");await AssertCatalogReadLocksAsync(sendingSid,"R04-S13 solicitud");}
                finally {approval.Release.TrySetResult();}
            }
            else
            {
                write=Writer(writing,f.Additional).ConfirmAsync(f.Additional.Actor,f.Additional.Student,input,default);
                await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                send=request.AcceptAsync(f.Original.Actor,f.Assignment,new(Guid.NewGuid(),"saved",f.ResultVersion.ToString("D"),null,false),default);
                try {await AssertWaitingAsync(sendingSid,send,"R04-S13 solicitud detrás de adicional");await AssertCatalogReadLocksAsync(writingSid,"R04-S13 adicional");}
                finally {gate.Release.TrySetResult();}
                await approval.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));await AssertCatalogReadLocksAsync(sendingSid,"R04-S13 solicitud después");approval.Release.TrySetResult();
            }
            var accepted=await send.WaitAsync(TimeSpan.FromSeconds(20));Assert.True(accepted.Decision.Allowed);Assert.Equal("queued",accepted.Value!.State);
            Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);
            await AssertSendUnaffectedAsync(f,accepted.Value.OperationId,"queued");
        }
    }

    [DirectSqlFact]
    public async Task R04S13_ActualDispatcherAndAdditionalAssignmentRemainCompatibleWithoutHttp()
    {
        foreach(var dispatchFirst in new[]{true,false})
        {
            var f=await SeedSendFixtureAsync();Guid operation;
            await using(var accepting=Database())operation=(await SendService(accepting,f.Original,new ApproveSyntheticMapping()).AcceptAsync(f.Original.Actor,f.Assignment,
                new(Guid.NewGuid(),"saved",f.ResultVersion.ToString("D"),null,false),default)).Value!.OperationId;
            var input=Input(await ReviewAsync(f.Additional));var directGate=new HoldAfterSql();var dispatchGate=new HoldAfterSql();
            await using var dispatching=Database(dispatchGate);var dispatchSid=await SessionIdAsync(dispatching);
            await using var writing=Database(dispatchFirst?null:directGate);var writeSid=await SessionIdAsync(writing);
            var dispatcher=new SqlActivitySendDispatchStore(dispatching,new SqlSyncCapabilityStateReader(dispatching),new(dispatching),new ApproveSyntheticMapping(),new SystemClock());
            Task<ActivitySendDispatchWork?> dispatch;Task<DirectConfirmationResult> write;
            if(dispatchFirst)
            {
                dispatch=dispatcher.BeginAsync(operation,default);await dispatchGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                write=Writer(writing,f.Additional).ConfirmAsync(f.Additional.Actor,f.Additional.Student,input,default);
                try {await AssertWaitingAsync(writeSid,write,"R04-S13 adicional detrás de despacho");await AssertCatalogReadLocksAsync(dispatchSid,"R04-S13 despacho");}
                finally {dispatchGate.Release.TrySetResult();}
            }
            else
            {
                write=Writer(writing,f.Additional).ConfirmAsync(f.Additional.Actor,f.Additional.Student,input,default);await directGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                dispatch=dispatcher.BeginAsync(operation,default);
                try {await AssertWaitingAsync(dispatchSid,dispatch,"R04-S13 despacho detrás de adicional");await AssertCatalogReadLocksAsync(writeSid,"R04-S13 adicional");}
                finally {directGate.Release.TrySetResult();}
                await dispatchGate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(20));await AssertCatalogReadLocksAsync(dispatchSid,"R04-S13 despacho después");dispatchGate.Release.TrySetResult();
            }
            Assert.NotNull(await dispatch.WaitAsync(TimeSpan.FromSeconds(20)));Assert.Equal("applied",(await write.WaitAsync(TimeSpan.FromSeconds(20))).Status);
            await AssertSendUnaffectedAsync(f,operation,"dispatching");
        }
    }

    private static async Task<int> SessionIdAsync(HubDbContext db){await db.Database.OpenConnectionAsync();return await db.Database.SqlQueryRaw<int>("SELECT CONVERT(int,@@SPID) AS [Value]").SingleAsync();}
    private async Task AssertWaitingAsync(int sid,Task work,string label)
    {
        var until=DateTime.UtcNow.AddSeconds(10);await using var observer=Database();
        while(DateTime.UtcNow<until&&!work.IsCompleted)
        {
            var modes=await observer.Database.SqlQuery<string>($"SELECT request_mode AS [Value] FROM sys.dm_tran_locks WHERE request_session_id={sid} AND resource_database_id=DB_ID() AND request_status<>'GRANT'").ToArrayAsync();
            if(modes.Length>0){output.WriteLine($"{label}: espera/conversión SQL observada [{string.Join(',',modes)}]");Assert.False(work.IsCompleted);return;}
            await Task.Delay(20);
        }
        if(work.IsFaulted)await work;
        Assert.Fail(label+": no se observó contención SQL verificable.");
    }
    private sealed class CatalogLock{public string Mode{get;set;}="";public string? TableName{get;set;}}
    private async Task AssertCatalogReadLocksAsync(int sid,string label)
    {
        await using var observer=Database();
        var locks=await observer.Database.SqlQuery<CatalogLock>($"""
            SELECT l.request_mode AS [Mode],
              CASE WHEN l.resource_type='OBJECT' THEN OBJECT_NAME(CONVERT(int,l.resource_associated_entity_id),l.resource_database_id)
                   ELSE OBJECT_NAME(p.object_id,l.resource_database_id) END AS [TableName]
            FROM sys.dm_tran_locks l LEFT JOIN sys.partitions p ON p.hobt_id=l.resource_associated_entity_id
            WHERE l.request_session_id={sid} AND l.resource_database_id=DB_ID() AND l.request_status='GRANT'
            """).ToArrayAsync();
        foreach(var table in new[]{"ACTIVITY_TYPE","CATALOG_ACTIVITY"})
        {
            var modes=locks.Where(x=>x.TableName==table).Select(x=>x.Mode).Distinct().ToArray();
            output.WriteLine($"{label}: {table} modos [{string.Join(',',modes)}]");
            Assert.Contains(modes,x=>x is "S" or "RangeS-S");Assert.DoesNotContain("X",modes);
        }
    }
    private sealed class HoldAfterSql:SaveChangesInterceptor
    {
        public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e,int result,CancellationToken token=default)
        {Entered.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(25),token);return result;}
    }
    private sealed class ApproveSyntheticMapping:IActivitySendMappingApproval
    {public Task<bool> IsApprovedAsync(Guid type,IReadOnlyList<PreparedSendField> fields,CancellationToken token)=>Task.FromResult(true);}
    private sealed class PausingApproval:IActivitySendMappingApproval
    {
        public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<bool> IsApprovedAsync(Guid type,IReadOnlyList<PreparedSendField> fields,CancellationToken token)
        {Entered.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(25),token);return true;}
    }
    private sealed record SendFixture(Fixture Original,Fixture Additional,Guid Assignment,Guid ResultVersion);
    private static async Task<SendFixture> SeedSendFixtureAsync()
    {
        var f=await SeedAsync();var first=f with {Activities=[f.Activities[0]]};Guid assignment;
        await using(var create=Database())assignment=(await Writer(create,first).ConfirmAsync(f.Actor,f.Student,Input(await ReviewAsync(first)),default)).Activities[0].AssignmentId;
        var actor=Guid.NewGuid();var session=Guid.NewGuid();var resultVersion=Guid.NewGuid();var now=DateTimeOffset.UtcNow;
        await using(var seed=Database())
        {
            seed.Accounts.Add(new UserAccount{Id=actor,Email=$"{actor:N}@example.invalid",Role=UserRole.SuperAdmin,Status=UserAccountStatus.Active,PasswordHash="synthetic",CreatedAtUtc=now});
            seed.Sessions.Add(new(){Id=session,UserId=actor,CreatedAtUtc=now,ExpiresAtUtc=now.AddHours(1)});
            seed.ActivityResults.Add(new(){Id=Guid.NewGuid(),AssignmentId=assignment,Version=resultVersion,Values="{\"criterionValue\":true,\"modules\":[],\"fields\":[]}",CriterionState="passed",IsComplete=true});
            await seed.SaveChangesAsync();
        }
        return new(f,f with {Actor=actor,Session=session,Activities=[f.Activities[1]]},assignment,resultVersion);
    }
    private static SendRequestService SendService(HubDbContext db,Fixture fixture,IActivitySendMappingApproval approval)
    {
        var capability=new SqlSyncCapabilityStateReader(db);var evidence=new SyncEvidenceReader(db,capability);var clock=new SystemClock();
        var store=new ActivitySendRequestStore(db,new(db),new(db),new ActivityResultRepository(db,evidence,clock),evidence,approval,clock);
        return new(store,new Source(fixture),new SqlRouteAssignmentMutationAuthorizer(db,BusinessAuth(db),new TransactionalSecurityEventWriter(db),clock),
            new SqlActivityResultSessionValidator(db,new ResultSession(fixture.Session),clock));
    }
    private static async Task AssertSendUnaffectedAsync(SendFixture fixture,Guid operation,string state)
    {
        await using var check=Database();var send=await check.ActivitySendRequests.SingleAsync(x=>x.OperationId==operation);
        Assert.Equal(state,send.State);Assert.Equal(fixture.Assignment,send.AssignmentId);Assert.Equal(fixture.ResultVersion,send.ResultVersion);
        Assert.Single(await check.ActivitySendAssignmentBarriers.Where(x=>x.OperationId==operation).ToArrayAsync());
        Assert.NotEmpty(await check.ActivitySendResourceBarriers.Where(x=>x.OperationId==operation).ToArrayAsync());
        Assert.False(await check.ActivitySendEvidence.AnyAsync(x=>x.OperationId==operation));
        Assert.Equal(2,await check.ActivityAssignments.CountAsync(x=>x.StudentId==fixture.Original.Student&&x.Status==0));
        Assert.Single(await check.ActivitySendRequests.Where(x=>x.StudentId==fixture.Original.Student).ToArrayAsync());
    }
}
