using Hub.Repositories.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hub.UnitTests.ActivityResults;

public sealed class ActivityResultRevisionPersistenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingRevisionsCannotBeEditedOrDeleted(bool delete)
    {
        await using var db = new HubDbContext(new DbContextOptionsBuilder<HubDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var revision = new ActivityResultRevisionRow { Id = Guid.NewGuid(), ResultId = Guid.NewGuid(), ActorId = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow, Values = "{}" };
        db.ActivityResultRevisions.Add(revision);
        await db.SaveChangesAsync();
        if (delete) db.ActivityResultRevisions.Remove(revision); else revision.Values = "{\"changed\":true}";
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }
}