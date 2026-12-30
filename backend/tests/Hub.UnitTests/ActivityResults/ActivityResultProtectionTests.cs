using System.Text.Json;
using Hub.Business.ActivityResults;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultProtectionTests
{
    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void ProtectsApprovalAndOnlyActuallySentFieldsUntilCorrectionIsConfirmed()
    {
        var assignment = Guid.NewGuid(); var sent = Guid.NewGuid(); var local = Guid.NewGuid();
        var before = new ActivityResultValues(J(80), [], [new(sent, J("enviado")), new(local, J("local"))]);
        var localChange = before with { Fields = [new(sent, J("enviado")), new(local, J("nuevo"))] };
        var sentChange = before with { Fields = [new(sent, J("corregido")), new(local, J("local"))] };
        var evidence = SyncEvidenceReadResult.Confirmed(new SyncEvidence(assignment, true, [sent], null));
        Assert.True(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, localChange, false));
        Assert.False(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, sentChange, false));
        Assert.True(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, sentChange, true));
        Assert.False(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, before with { CriterionValue = J(90) }, false));
    }

    [Fact]
    public void UnavailableOrMismatchedEvidenceCannotBeTreatedAsAbsent()
    {
        var assignment = Guid.NewGuid();
        var values = new ActivityResultValues(null, [], []);
        Assert.True(ActivityResultProtectionPolicy.CanApply(assignment, SyncEvidenceReadResult.AuthoritativeAbsent(), values, values, false));
        Assert.Throws<InvalidOperationException>(() => ActivityResultProtectionPolicy.CanApply(assignment, SyncEvidenceReadResult.Unavailable(), values, values, false));
        var evidence = SyncEvidenceReadResult.Confirmed(new SyncEvidence(Guid.NewGuid(), true, [], null));
        Assert.Throws<InvalidOperationException>(() => ActivityResultProtectionPolicy.CanApply(assignment, evidence, values, values, false));
    }

    [Fact]
    public void AChangedModuleResultAlsoRequiresCorrection()
    {
        var assignment = Guid.NewGuid(); var module = Guid.NewGuid();
        var before = new ActivityResultValues(null, [new(module, J(true))], []);
        var after = before with { Modules = [new(module, J(false))] };
        var evidence = SyncEvidenceReadResult.Confirmed(new SyncEvidence(assignment, true, [], null));
        Assert.False(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, after, false));
        Assert.True(ActivityResultProtectionPolicy.CanApply(assignment, evidence, before, after, true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingBarrierCannotBeBypassedByCorrectionConfirmation(bool confirmed)
    {
        var assignment = Guid.NewGuid(); var sent = Guid.NewGuid(); var local = Guid.NewGuid();
        var before = new ActivityResultValues(J(true), [], [new(sent, J("valor")), new(local, J("local"))]);
        var barrier = SyncEvidenceReadResult.AuthoritativeAbsent().WithTemporaryProtection([sent]);
        Assert.False(ActivityResultProtectionPolicy.CanApply(assignment, barrier, before, before with { CriterionValue = J(false) }, confirmed));
        Assert.False(ActivityResultProtectionPolicy.CanApply(assignment, barrier, before, before with { Fields = [new(sent, J("nuevo")), new(local, J("local"))] }, confirmed));
        Assert.True(ActivityResultProtectionPolicy.CanApply(assignment, barrier, before, before with { Fields = [new(sent, J("valor")), new(local, J("nuevo"))] }, confirmed));
    }
}
