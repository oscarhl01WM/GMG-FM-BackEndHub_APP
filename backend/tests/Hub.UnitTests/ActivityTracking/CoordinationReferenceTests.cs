using Hub.Api.ActivityTracking;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
using Xunit;

namespace Hub.UnitTests.ActivityTracking;

public sealed class CoordinationReferenceTests
{
    [Fact]
    public void ReferencesAreOpaqueBoundToActorAndRejectInvalidTokens()
    {
        var service = new CoordinationReferenceService(new EphemeralDataProtectionProvider());
        var actor = Guid.NewGuid();
        var token = service.Protect(actor, "crm-owner-id");
        Assert.DoesNotContain("crm-owner-id", token);
        Assert.Equal("crm-owner-id", service.Unprotect(actor, token));
        Assert.Null(service.Unprotect(Guid.NewGuid(), token));
        Assert.Null(service.Unprotect(actor, "invalid"));
    }

    [Fact]
    public void ExpiredReferencesCannotBeUsed()
    {
        var provider = new EphemeralDataProtectionProvider();
        var actor = Guid.NewGuid();
        var protector = provider.CreateProtector("Hub.ActivityTracking.Coordination.v1").ToTimeLimitedDataProtector();
        var expired = protector.Protect(JsonSerializer.Serialize(new { ActorId = actor, OwnerId = "owner" }), DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Null(new CoordinationReferenceService(provider).Unprotect(actor, expired));
    }
}
