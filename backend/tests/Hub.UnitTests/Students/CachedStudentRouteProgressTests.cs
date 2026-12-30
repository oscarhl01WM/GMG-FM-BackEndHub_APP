using Hub.Business.Authorization;
using Hub.Business.RouteAssignments;
using Hub.Business.Students;
using Hub.Models.Enums;
using Hub.Models.Students;
using Xunit;

namespace Hub.UnitTests.Students;

public sealed class CachedStudentRouteProgressTests
{
    [Fact]
    public async Task RouteFilterUsesAllCandidatesBeforePagingAndReportsUnavailableRoutes()
    {
        var firstVersion = Guid.NewGuid(); var secondVersion = Guid.NewGuid();
        var students = Enumerable.Range(0, 24).Select(index =>
            new StudentReference(Guid.NewGuid(), $"deal-{index}", $"contact-{index}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(students);
        var source = new ProgressSource();
        foreach (var student in students.Take(21))
            source.Values[student.Id] = new(new("available", 1, 1, 100), "green", new("available", "Ruta ejemplo", firstVersion, 1));
        source.Values[students[21].Id] = new(new("available", 1, 1, 100), "green", new("available", "Ruta ejemplo", secondVersion, 2));
        source.Values[students[22].Id] = new(new("no_route", null, null, 0), "no_route", new("no_route", null));
        source.Values[students[23].Id] = new(new("unavailable", null, null, null), "unavailable", new("unavailable", null));
        var result = await Service(data, Populate(students), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 2, new Dictionary<string, string> { ["route"] = $"ref:{firstVersion:D}" }, null, null, null, default);
        Assert.Equal(21, result.Total);
        Assert.Single(result.Items);
        Assert.Equal(2, result.TotalPages);
        Assert.Equal(new[] { 1, 2 }, result.RouteOptions!.Select(option => option.Version));
        Assert.True(result.DataStatus!.Partial);
        Assert.True(result.DataStatus.RouteFilterPartial);
        Assert.True(result.DataStatus.RouteOptionsPartial);
    }

    [Fact]
    public async Task NoRouteFilterAndKnownFalseProgressKeepPartialFlagsAccurate()
    {
        var students = Enumerable.Range(0, 3).Select(index =>
            new StudentReference(Guid.NewGuid(), $"deal-{index}", $"contact-{index}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(students);
        var source = new ProgressSource();
        source.Values[students[0].Id] = new(new("no_route", null, null, 0), "no_route", new("no_route", null));
        source.Values[students[1].Id] = new(new("available", 1, 1, 100), "green", new("available", "Ruta", Guid.NewGuid(), 1));
        source.Values[students[2].Id] = new(new("available", 1, 1, 100), "unavailable", new("unavailable", null));
        var result = await Service(data, Populate(students), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["route"] = "none" }, null, null, new StudentProgressRange(0, 0), default);
        Assert.Equal(students[0].Id, Assert.Single(result.Items).Id);
        Assert.False(result.DataStatus!.Partial);
        Assert.False(result.DataStatus.RouteFilterPartial);
        Assert.True(result.DataStatus.RouteOptionsPartial);
    }

    [Fact]
    public async Task RouteFilterCanMatchWhenProgressAndTrackingAreUnavailable()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var version = Guid.NewGuid();
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var source = new ProgressSource();
        source.Values[student.Id] = new(new("unavailable", null, null, null), "unavailable",
            new("available", "Ruta", version, 1));
        var result = await Service(data, Populate([student]), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["route"] = $"ref:{version:D}" }, null, null, null, default);
        Assert.Equal(student.Id, Assert.Single(result.Items).Id);
        Assert.False(result.DataStatus!.Partial);
        Assert.False(result.DataStatus.RouteOptionsPartial);
    }

    [Fact]
    public async Task UnknownRouteWithNoConfirmedMatchesMarksFilteredResultsPartial()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var source = new ProgressSource();
        source.Values[student.Id] = new(new("unavailable", null, null, null), "unavailable", new("unavailable", null));
        var result = await Service(data, Populate([student]), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["route"] = "none" }, null, null, null, default);
        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
        Assert.True(result.DataStatus!.Partial);
        Assert.True(result.DataStatus.RouteFilterPartial);
        Assert.True(result.DataStatus.RouteOptionsPartial);
    }

    [Theory]
    [InlineData("ref:invalida")]
    [InlineData("otra")]
    [InlineData("ref:00000000-0000-0000-0000-000000000000")]
    public async Task RejectsInvalidRouteFilter(string filter)
    {
        var data = new StudentDirectoryServiceTests.FakeData([]);
        await Assert.ThrowsAsync<ArgumentException>(() => Service(data, Populate([]), new ProgressSource()).ListAsync(
            data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin, "Activo", 1,
            new Dictionary<string, string> { ["route"] = filter }, null, null, null, default));
    }

    [Theory]
    [InlineData("available", "Ruta de prueba")]
    [InlineData("no_route", null)]
    [InlineData("unavailable", null)]
    public async Task ProjectsCurrentRouteIndependentlyOfProgressAvailability(string status, string? name)
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var source = new ProgressSource();
        source.Values[student.Id] = new(new("unavailable", null, null, null), "unavailable", new(status, name));
        var result = await Service(data, Populate([student]), source).ListAsync(data.ActorId(UserRole.SuperAdmin),
            UserRole.SuperAdmin, "Activo", 1, null, null, null, null, default);
        Assert.Equal(new CurrentRouteValue(status, name), Assert.Single(result.Items).CurrentRoute);
    }

    [Theory]
    [InlineData("Adecuado", "green")]
    [InlineData("ATENCION", "yellow")]
    [InlineData("prioridad", "orange")]
    [InlineData("critico", "red")]
    [InlineData("verde", "green")]
    [InlineData("Más de 10 % y hasta 30 % reprobadas", "yellow")]
    public async Task TextFilterAcceptsCurrentAndPriorLabels(string query, string expected)
    {
        var statuses = new[] { "green", "yellow", "orange", "red" };
        var students = statuses.Select((_, index) => new StudentReference(Guid.NewGuid(), $"deal-{index}", $"contact-{index}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(students);
        var source = new ProgressSource();
        for (var index = 0; index < statuses.Length; index++)
            source.Values[students[index].Id] = new(new("available", 1, 1, 100), statuses[index]);
        var result = await Service(data, Populate(students), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["trackingStatus"] = query }, null, null, null, default);
        Assert.Equal(expected, Assert.Single(result.Items).TrackingStatus);
    }

    [Theory]
    [InlineData("green")]
    [InlineData("yellow")]
    [InlineData("orange")]
    [InlineData("red")]
    [InlineData("no_results")]
    [InlineData("insufficient_results")]
    [InlineData("no_route")]
    public async Task DropdownSelectsTheExactStatusBeforePagination(string selected)
    {
        var statuses = new[] { "green", "yellow", "orange", "red", "no_results", "insufficient_results", "no_route" };
        var students = statuses.Select((_, index) => new StudentReference(Guid.NewGuid(), $"deal-{index}", $"contact-{index}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(students);
        var source = new ProgressSource();
        for (var index = 0; index < statuses.Length; index++)
            source.Values[students[index].Id] = new(new("available", 1, 1, 100), statuses[index]);
        var result = await Service(data, Populate(students), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["trackingStatus"] = selected }, null, null, null, default);
        Assert.Equal(selected, Assert.Single(result.Items).TrackingStatus);
        Assert.Equal(1, result.Total);
        Assert.False(result.DataStatus!.Partial);
    }

    [Fact]
    public async Task AppliesBothFiltersBeforePagingAndReportsUnknownCandidates()
    {
        var students = Enumerable.Range(0, 23).Select(index =>
            new StudentReference(Guid.NewGuid(), $"deal-{index}", $"contact-{index}")).ToArray();
        var data = new StudentDirectoryServiceTests.FakeData(students);
        var store = Populate(students);
        var source = new ProgressSource();
        foreach (var student in students.Take(21)) source.Values[student.Id] = new(new("available", 1, 3, 33.33m), "green");
        source.Values[students[21].Id] = new(new("unavailable", null, null, null), "unavailable");
        source.Values[students[22].Id] = new(new("no_route", null, null, 0), "no_route");
        var result = await Service(data, store, source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 2, new Dictionary<string, string> { ["trackingStatus"] = "VERDE" }, null, null,
            new StudentProgressRange(33.33m, 33.34m), default);

        Assert.Single(result.Items);
        Assert.Equal(21, result.Total);
        Assert.Equal(2, result.TotalPages);
        Assert.True(result.DataStatus!.Partial);
        Assert.True(result.DataStatus.ProgressFilterPartial);
        Assert.True(result.DataStatus.TrackingFilterPartial);
        Assert.Equal(23, source.LastIds.Count);
    }

    [Fact]
    public async Task KnownFalseFilterDoesNotMarkOtherUnknownFilterPartial()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var source = new ProgressSource();
        source.Values[student.Id] = new(new("available", 1, 1, 100), "unavailable");
        var result = await Service(data, Populate([student]), source).ListAsync(data.ActorId(UserRole.SuperAdmin), UserRole.SuperAdmin,
            "Activo", 1, new Dictionary<string, string> { ["trackingStatus"] = "rojo" }, null, null,
            new StudentProgressRange(0, 20), default);
        Assert.Empty(result.Items);
        Assert.False(result.DataStatus!.Partial);
        Assert.False(result.DataStatus.TrackingFilterPartial);
    }

    [Fact]
    public async Task UnavailableValuesRemainVisibleWithoutIndicatorFilters()
    {
        var student = new StudentReference(Guid.NewGuid(), "deal", "contact");
        var data = new StudentDirectoryServiceTests.FakeData([student]);
        var result = await Service(data, Populate([student]), new ProgressSource()).ListAsync(data.ActorId(UserRole.SuperAdmin),
            UserRole.SuperAdmin, "Activo", 1, null, null, null, null, default);
        var row = Assert.Single(result.Items);
        Assert.Equal("unavailable", row.RouteProgress!.Status);
        Assert.Equal("unavailable", row.TrackingStatus);
        Assert.False(result.DataStatus!.Partial);
    }

    private static StudentCacheServiceTests.Store Populate(IEnumerable<StudentReference> students)
    {
        var store = new StudentCacheServiceTests.Store();
        foreach (var student in students)
            store.Profiles[student.Id] = new(student.Id, 0, student.HubspotContactId)
            { FirstName = "Prueba", State = "Activo", DealState = StudentCacheComponentState.Available,
                ContactState = StudentCacheComponentState.Available, DealFetchedAtUtc = DateTimeOffset.UtcNow,
                ContactFetchedAtUtc = DateTimeOffset.UtcNow };
        return store;
    }

    private static CachedStudentDirectoryService Service(StudentDirectoryServiceTests.FakeData data,
        StudentCacheServiceTests.Store store, IRouteProgressSource source)
    {
        var authorization = new BusinessAuthorizationService(data, data, data, data);
        return new(data, new StudentCacheService(store, TimeProvider.System, TimeSpan.FromHours(8), 100),
            authorization, new BusinessBatchAuthorizationService(authorization), TimeProvider.System, source);
    }

    private sealed class ProgressSource : IRouteProgressSource
    {
        public Dictionary<Guid, RouteProgressSummary> Values { get; } = [];
        public IReadOnlyCollection<Guid> LastIds { get; private set; } = [];
        public Task<IReadOnlyDictionary<Guid, RouteProgressSummary>> ReadAsync(Guid actorId,
            IReadOnlyCollection<Guid> studentIds, CancellationToken cancellationToken)
        {
            LastIds = studentIds.ToArray();
            return Task.FromResult<IReadOnlyDictionary<Guid, RouteProgressSummary>>(Values);
        }
    }
}
