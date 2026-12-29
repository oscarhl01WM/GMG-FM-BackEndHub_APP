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

    private static HubDbContext CreateContext() => new(new DbContextOptionsBuilder<HubDbContext>()
        .UseSqlServer("Server=unused;Database=unused;Integrated Security=true;TrustServerCertificate=true").Options);
}