using Hub.Business.Activities;
using Hub.Business.ActivityTypes;
using Hub.Models.ActivityTypes;
using Xunit;

namespace Hub.UnitTests.Activities;

public sealed class ActivityTypeDefaultsTests
{
    [Fact]
    public async Task SavesConfirmedCriterionOnType()
    {
        var type = new ActivityType(Guid.NewGuid(), "Cursos", "courses", "select");
        var repository = new Repository(type);
        var service = new UpdateActivityTypeDefaultsService(repository);

        var result = await service.UpdateAsync(type.Id, [], [new("minimumGrade", 70)],
            CancellationToken.None);

        Assert.Equal(ActivityTypeDefaultsResult.Saved, result);
        Assert.Contains("minimumGrade", type.DefaultCriteria);
        Assert.Equal(1, repository.Writes);
    }

    [Fact]
    public async Task InvalidCriteriaDoNotChangeType()
    {
        var type = new ActivityType(Guid.NewGuid(), "Cursos", "courses", "select");
        var repository = new Repository(type);
        var result = await new UpdateActivityTypeDefaultsService(repository)
            .UpdateAsync(type.Id, [], [new("minimumGrade", 101)], CancellationToken.None);

        Assert.Equal(ActivityTypeDefaultsResult.Invalid, result);
        Assert.Equal("[]", type.DefaultCriteria);
        Assert.Equal(0, repository.Writes);
    }

    [Fact]
    public async Task StaleVersionDoesNotWrite()
    {
        var type = new ActivityType(Guid.NewGuid(), "Cursos", "courses", "select");
        var repository = new Repository(type);
        var result = await new UpdateActivityTypeDefaultsService(repository)
            .UpdateAsync(type.Id, [1], [], CancellationToken.None);

        Assert.Equal(ActivityTypeDefaultsResult.Conflict, result);
        Assert.Equal(0, repository.Writes);
    }

    private sealed class Repository(ActivityType item) : IActivityTypeRepository
    {
        public int Writes { get; private set; }
        public Task<IReadOnlyList<ActivityType>> ListAsync(CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityType?> FindByIdAsync(Guid id, CancellationToken token) => Task.FromResult<ActivityType?>(id == item.Id ? item : null);
        public Task<ActivityTypeWriteResult> CreateAsync(ActivityType item, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();
        public Task<ActivityTypeWriteResult> UpdateConfigurationAsync(ActivityType item, byte[] version, IReadOnlyList<string> names, CancellationToken token) => throw new NotSupportedException();

        public Task<ActivityTypeWriteResult> UpdateAsync(ActivityType item, byte[] version, CancellationToken token)
        { Writes++; return Task.FromResult(ActivityTypeWriteResult.Saved); }
    }
}
