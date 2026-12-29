using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class StudentCacheRecordTests
{
    [Fact]
    public void Snapshot_CannotReplaceNewerSuccessfulDataOrClearItOnFailure()
    {
        var student = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
        var current = new StudentCrmCacheRecord(student, 1, "contact")
        {
            FirstName = "Ana", ContactFetchedAtUtc = now, ContactState = StudentCacheComponentState.Available
        };
        var older = new StudentCrmCacheRecord(student, 1, "contact")
        {
            FirstName = "Anterior", ContactFetchedAtUtc = now.AddMinutes(-1), ContactState = StudentCacheComponentState.Available
        };
        var failed = new StudentCrmCacheRecord(student, 1, "contact")
        {
            ContactFetchedAtUtc = now, ContactState = StudentCacheComponentState.Error, ContactLastFailureAtUtc = now.AddMinutes(1)
        };
        Assert.False(older.DoesNotRegressFrom(current));
        Assert.False(failed.DoesNotRegressFrom(current));
        failed.FirstName = "Ana";
        failed.ContactState = StudentCacheComponentState.Available;
        Assert.True(failed.DoesNotRegressFrom(current));
    }

    [Fact]
    public void Snapshot_IsRejectedAfterAssociationChangesBack()
    {
        var student = new StudentRecord(Guid.NewGuid(), "deal", "contact-a");
        var cache = new StudentCrmCacheRecord(student.Id, student.AssociationGeneration, student.HubspotContactId);
        Assert.True(cache.Matches(student));
        student.ChangeContact("contact-b");
        student.ChangeContact("contact-a");
        Assert.False(cache.Matches(student));
    }

    [Fact]
    public void Snapshot_RequiresOrdinalContactEquality()
    {
        var student = new StudentRecord(Guid.NewGuid(), "deal", "contact-a");
        var cache = new StudentCrmCacheRecord(student.Id, student.AssociationGeneration, "contact-a ");
        Assert.False(cache.Matches(student));
    }
}
