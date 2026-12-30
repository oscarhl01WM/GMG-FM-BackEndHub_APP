using Hub.Models.Identity;
using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultPersistenceModelTests
{
    [Fact]
    public void ResultIsUniquePerAssignmentAndHasConcurrencyAndRestrictiveReferences()
    {
        using var db = CreateContext();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ActivityResultRow))!;
        var assignment = entity.FindProperty(nameof(ActivityResultRow.AssignmentId))!;
        Assert.True(entity.GetIndexes().Single(index => index.Properties.SequenceEqual([assignment])).IsUnique);
        Assert.True(entity.FindProperty(nameof(ActivityResultRow.Version))!.IsConcurrencyToken);
        Assert.Contains(entity.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(ActivityAssignmentRow) && key.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(entity.GetCheckConstraints(), constraint => constraint.Sql.Contains("ISJSON"));
    }

    [Fact]
    public void RevisionReferencesResultAndActorWithRestrictiveDelete()
    {
        using var db = CreateContext();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ActivityResultRevisionRow))!;
        Assert.Contains(entity.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(ActivityResultRow) && key.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(entity.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(UserAccount) && key.DeleteBehavior == DeleteBehavior.Restrict);
        Assert.Contains(entity.GetCheckConstraints(), constraint => constraint.Sql.Contains("ISJSON"));
    }

    [Fact]
    public void SendBarriersAreUniqueAndEvidenceMatchesAssignmentAndVersion()
    {
        using var db = CreateContext();
        var model = db.GetService<IDesignTimeModel>().Model;
        var barrier = model.FindEntityType(typeof(ActivitySendAssignmentBarrierRow))!;
        Assert.Equal(nameof(ActivitySendAssignmentBarrierRow.AssignmentId), Assert.Single(barrier.FindPrimaryKey()!.Properties).Name);
        Assert.Contains(barrier.GetIndexes(), index => index.IsUnique && index.Properties.Select(property => property.Name).SequenceEqual(["OperationId"]));
        Assert.Contains(barrier.GetForeignKeys(), key => key.Properties.Select(property => property.Name).SequenceEqual(["OperationId", "AssignmentId"]));
        var resource = model.FindEntityType(typeof(ActivitySendResourceBarrierRow))!;
        Assert.Equal(nameof(ActivitySendResourceBarrierRow.ResourceKey), Assert.Single(resource.FindPrimaryKey()!.Properties).Name);
        var evidence = model.FindEntityType(typeof(ActivitySendEvidenceRow))!;
        Assert.Contains(evidence.GetForeignKeys(), key => key.Properties.Select(property => property.Name).SequenceEqual(["OperationId", "AssignmentId", "ResultVersion"]));
        Assert.Contains(evidence.GetCheckConstraints(), constraint => constraint.Sql.Contains("already_present"));
        var request = model.FindEntityType(typeof(ActivitySendRequestRow))!;
        Assert.True(request.FindProperty(nameof(ActivitySendRequestRow.Version))!.IsConcurrencyToken);
        Assert.Contains(request.GetCheckConstraints(), constraint => constraint.Sql.Contains("unknown"));
    }

    private static HubDbContext CreateContext() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseSqlServer("Server=unused;Database=unused;Integrated Security=true;TrustServerCertificate=true").Options);
}
