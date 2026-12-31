using Hub.Api.Observability;
using Hub.Business.Authorization;
using Hub.Business.DirectActivityAssignments;
using Hub.Models.Coverages;
using Hub.Models.Enums;
using Hub.Models.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.DirectActivityAssignments;

public sealed partial class DirectActivityAssignmentWriterTests
{
    [DirectSqlFact]
    public async Task EnforcesOwnCoverageCrossPortfolioAndHistoricalPermissionsFromDatabase()
    {
        foreach(var mode in new[]{"own","coverage","cross","denied","historical","deactivated","revoked-session"})
        {
            var fixture=await SeedAsync(); var input=Input(await ReviewAsync(fixture)); var owner=Guid.NewGuid();
            var ownerEmail=$"{owner:N}@example.invalid"; Guid? coverageId=null;
            await using(var setup=Database())
            {
                var actor=await setup.Accounts.SingleAsync(x=>x.Id==fixture.Actor);
                if(mode is "own" or "coverage" or "cross" or "denied")actor.Role=UserRole.Coordination;
                if(mode=="own"){owner=fixture.Actor;ownerEmail=actor.Email;}
                else setup.Accounts.Add(new UserAccount{Id=owner,Email=ownerEmail,Role=UserRole.Coordination,Status=UserAccountStatus.Active,
                    PasswordHash="synthetic",CreatedAtUtc=DateTimeOffset.UtcNow});
                if(mode=="cross")actor.CanEditAcrossPortfolios=true;
                if(mode=="coverage")
                {
                    var today=new Hub.Business.Coverages.LocalDateProvider(new SystemClock()).Today();
                    var coverage=new Coverage(owner,fixture.Actor,fixture.Actor,today.AddDays(-1),today.AddDays(1),DateTimeOffset.UtcNow);
                    coverageId=coverage.Id; setup.Coverages.Add(coverage);
                }
                if(mode=="deactivated")actor.Status=UserAccountStatus.Deactivated;
                if(mode=="revoked-session")(await setup.Sessions.SingleAsync(x=>x.Id==fixture.Session)).RevokedAtUtc=DateTimeOffset.UtcNow;
                await setup.SaveChangesAsync();
            }
            fixture=fixture with {Owner=owner,OwnerEmail=ownerEmail,State=mode=="historical"?BusinessLifecycleState.Graduated:BusinessLifecycleState.Active};
            await using var db=Database();
            if(mode is "own" or "coverage" or "cross")
            {
                Assert.Equal("applied",(await Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default)).Status);
                var decision=await db.SecurityEvents.SingleAsync(x=>x.ActorAccountId==fixture.Actor&&x.Action==SecurityEventAction.BusinessMutationDecision);
                Assert.Equal(mode=="own"?AuthorizationBasis.OwnPortfolio:mode=="coverage"?AuthorizationBasis.ActiveCoverage:AuthorizationBasis.CrossPortfolioPermission,decision.AuthorizationBasis);
                Assert.Equal(coverageId,decision.CoverageId);
            }
            else
            {
                var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default));
                Assert.Equal(mode=="historical"?"business_ineligible":mode is "deactivated" or "revoked-session"?"session_invalid":"permission_denied",error.Code);
                Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
                Assert.False(await db.SecurityEvents.AnyAsync(x=>x.ActorAccountId==fixture.Actor&&x.Action==SecurityEventAction.ActivityAssignmentCreated));
            }
        }
    }

    [DirectSqlFact]
    public async Task RevokedCoverageAfterReviewDeniesWholeBusinessAndAuditsDenial()
    {
        var fixture=await SeedAsync(); var owner=Guid.NewGuid(); var email=$"{owner:N}@example.invalid";
        Guid coverageId;
        await using(var setup=Database())
        {
            (await setup.Accounts.SingleAsync(x=>x.Id==fixture.Actor)).Role=UserRole.Coordination;
            setup.Accounts.Add(new UserAccount{Id=owner,Email=email,Role=UserRole.Coordination,Status=UserAccountStatus.Active,PasswordHash="synthetic",CreatedAtUtc=DateTimeOffset.UtcNow});
            var today=new Hub.Business.Coverages.LocalDateProvider(new SystemClock()).Today();
            var coverage=new Coverage(owner,fixture.Actor,fixture.Actor,today.AddDays(-1),today.AddDays(1),DateTimeOffset.UtcNow);
            setup.Coverages.Add(coverage);coverageId=coverage.Id;await setup.SaveChangesAsync();
        }
        fixture=fixture with {Owner=owner,OwnerEmail=email};var input=Input(await ReviewAsync(fixture));
        await using(var revoke=Database()){(await revoke.Coverages.SingleAsync(x=>x.Id==coverageId)).Revoke(fixture.Actor,DateTimeOffset.UtcNow);await revoke.SaveChangesAsync();}
        await using var db=Database();
        var error=await Assert.ThrowsAsync<DirectAssignmentException>(()=>Writer(db,fixture).ConfirmAsync(fixture.Actor,fixture.Student,input,default));
        Assert.Equal("permission_denied",error.Code);
        Assert.False(await db.ActivityAssignments.AnyAsync(x=>x.StudentId==fixture.Student));
        Assert.True(await db.SecurityEvents.AnyAsync(x=>x.ActorAccountId==fixture.Actor&&x.Action==SecurityEventAction.BusinessMutationDecision&&x.Outcome==SecurityEventOutcome.Denied));
    }
}
